import { spawn } from 'node:child_process';
import { mkdtempSync, rmSync, rmdirSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { maxWaitMs } from './testing.js';

const operationTimeoutMs = 12_000;
const launchTimeoutMs = 20_000;
const maxOutputBytes = 12 * 1024 * 1024;
const script = fileURLToPath(new URL('./windows.ps1', import.meta.url));
const executable = join(
  process.env.SystemRoot ?? 'C:\\Windows',
  'System32',
  'WindowsPowerShell',
  'v1.0',
  'powershell.exe'
);

export function windows(operation, signal) {
  const request = JSON.stringify(operation);
  const timeoutMs = ['launch', 'launch_exe'].includes(operation.operation)
    ? launchTimeoutMs
    : operationTimeoutMs + (operation.operation === 'check' ? Math.min(operation.timeoutMs ?? 0, maxWaitMs) : 0);
  return new Promise((resolve, reject) => {
    const child = spawn(executable, ['-NoProfile', '-NonInteractive', '-Mta', '-File', script], {
      windowsHide: true,
      signal: AbortSignal.any([AbortSignal.timeout(timeoutMs), ...(signal ? [signal] : [])])
    });
    const chunks = [];
    let bytes = 0;
    child.stdin.on('error', () => {});
    child.stderr.resume();
    child.stdout.on('data', (chunk) => {
      bytes += chunk.length;
      if (bytes > maxOutputBytes) {
        reject(
          new Error('The Windows operation exceeded its output limit. Observe the target before repeating an action.')
        );
        child.kill();
      } else {
        chunks.push(chunk);
      }
    });
    child.once('error', (error) => {
      reject(
        error.name === 'AbortError'
          ? new Error(
              'The Windows operation stopped or timed out. An action already delivered may still take effect. Observe before retrying.'
            )
          : error
      );
    });
    child.once('close', (code) => {
      try {
        const reply = JSON.parse(Buffer.concat(chunks).toString('utf8'));
        if (typeof reply.error === 'string') throw new Error(reply.error);
        if (code !== 0 || !Object.hasOwn(reply, 'result')) throw new SyntaxError('Invalid reply');
        resolve(reply.result);
      } catch (error) {
        reject(
          error instanceof SyntaxError
            ? new Error(
                'The Windows helper returned no result. Check that Windows PowerShell can run the packaged script. Observe before retrying an action.'
              )
            : error
        );
      }
    });
    child.stdin.end(request, 'utf8');
  });
}

export async function foreground(operation, signal) {
  if (signal?.aborted) throw new Error('Foreground input was cancelled.');
  const directory = mkdtempSync(join(tmpdir(), 'pi-third-hand-'));
  const cancelPath = join(directory, 'cancel');
  const cancel = () => writeFileSync(cancelPath, '');
  signal?.addEventListener('abort', cancel, { once: true });
  try {
    // Let the helper run its focus-restoration code when the user stops the gesture.
    return await windows({ ...operation, cancelPath });
  } finally {
    signal?.removeEventListener('abort', cancel);
    rmSync(cancelPath, { force: true });
    rmdirSync(directory);
  }
}

export function markWindow(window, signal, onClose) {
  return new Promise((resolve, reject) => {
    const child = spawn(executable, ['-NoProfile', '-NonInteractive', '-Sta', '-File', script], {
      windowsHide: true,
      signal
    });
    let stdout = '';
    let ready = false;
    const startup = setTimeout(() => child.kill(), operationTimeoutMs);
    startup.unref();
    child.stdin.on('error', () => {});
    child.stderr.resume();
    child.stdout.setEncoding('utf8');
    child.stdout.on('data', (data) => {
      if (ready) return;
      stdout += data;
      if (stdout.includes('PI_THIRD_HAND_BORDER_READY')) {
        ready = true;
        clearTimeout(startup);
        resolve();
      } else if (stdout.length > 8192) child.kill();
    });
    child.once('error', reject);
    child.once('close', () => {
      clearTimeout(startup);
      if (ready && !signal.aborted) onClose();
      if (!ready) {
        let detail = '';
        try {
          const reply = JSON.parse(stdout);
          if (typeof reply.error === 'string') detail = ` ${reply.error}`;
        } catch {
          /* The helper may have exited before it could report an error. */
        }
        reject(new Error(`Pi Third Hand could not show the control border. Window control was released.${detail}`));
      }
    });
    child.stdin.end(JSON.stringify({ operation: 'border', window, ownerPid: process.pid }), 'utf8');
  });
}
