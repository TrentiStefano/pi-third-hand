import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, realpath, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, join } from 'node:path';
import { createInterface } from 'node:readline';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const cli = process.env.PI_THIRD_HAND_TEST_RPC_CLI;
const local = (relative) => fileURLToPath(new URL(relative, import.meta.url));

test(
  'real Pi RPC tests a form, follows its nested dialogs and file picker, and returns to the form',
  { skip: process.platform !== 'win32' || !cli, timeout: 90000 },
  async (t) => {
    const temp = await realpath(tmpdir());
    const state = await mkdtemp(join(temp, 'third-hand-rpc-'));
    const title = `Pi Third Hand RPC selector fixture ${process.pid}`;
    const fixture = spawn(
      'powershell.exe',
      ['-NoProfile', '-NonInteractive', '-Sta', '-File', local('./fixture.ps1'), title, '-TraceBorder'],
      { windowsHide: true }
    );
    const fixtureExit = once(fixture, 'close');
    let fixtureOutput = '';
    fixture.stdout.setEncoding('utf8').on('data', (data) => {
      fixtureOutput += data;
    });
    t.signal.addEventListener('abort', () => fixture.kill(), { once: true });
    let pi;
    let piExit;
    try {
      const [ready] = await Promise.race([once(fixture.stdout, 'data'), fixtureExit]);
      assert.match(String(ready), /ready/);
      pi = spawn(
        process.execPath,
        [
          cli,
          '--mode',
          'rpc',
          '--offline',
          '--no-session',
          '--no-extensions',
          '--no-skills',
          '--provider',
          'local-fixture',
          '--model',
          'smoke',
          '--extension',
          process.env.PI_THIRD_HAND_TEST_PACKAGE ?? local('..'),
          '--extension',
          local('./rpc-fixture-provider.mjs')
        ],
        {
          cwd: state,
          env: { ...process.env, PI_CODING_AGENT_DIR: state, PI_THIRD_HAND_LOCAL_RPC: '1' },
          windowsHide: true
        }
      );
      piExit = once(pi, 'close');
      t.signal.addEventListener('abort', () => pi.kill(), { once: true });
      let diagnostics = '';
      pi.stderr.on('data', (data) => {
        diagnostics += data;
      });
      const send = (event) => pi.stdin.write(JSON.stringify(event) + '\n');
      send({ id: 'attach', type: 'prompt', message: '/windows-attach' });
      const results = [];
      const notifications = [];
      for await (const line of createInterface({ input: pi.stdout })) {
        const event = JSON.parse(line);
        if (event.type === 'extension_ui_request' && event.method === 'select') {
          assert.match(event.title, /^piframe-local:/);
          const value = event.options.find((option) => option.includes(`${title} (`));
          assert.ok(value, 'fixture appears in approval dialog');
          send({ type: 'extension_ui_response', id: event.id, value });
        }
        if (event.type === 'response' && event.id === 'attach') {
          assert.equal(event.success, true, event.error);
          send({ id: 'run', type: 'prompt', message: 'Edit and assert the sample field.' });
        }
        if (event.type === 'extension_ui_request' && event.method === 'notify') notifications.push(event.message);
        if (event.type === 'tool_execution_end') {
          assert.equal(
            event.isError,
            results.length === 3,
            JSON.stringify({
              step: results.length,
              text: event.result.content[0]?.text,
              last: results.at(-1)?.[0].text,
              notifications
            })
          );
          results.push(event.result.content);
        }
        if (event.type === 'agent_end') break;
      }
      assert.equal(results.length, 16, diagnostics);
      assert.match(results[1][0].text, /verified by read-back/);
      assert.equal(JSON.parse(results[2][0].text).matched, true);
      const failure = JSON.parse(results[3][0].text);
      assert.equal(failure.matched, false);
      assert.equal(failure.control.value, 'RPC assertion café');
      assert.ok(failure.evidence.controls.some(({ name, role }) => name === 'Example text' && role === 'Edit'));
      const image = results[3][1];
      assert.equal(image.mimeType, 'image/png');
      assert.equal(Buffer.from(image.data, 'base64').subarray(1, 4).toString(), 'PNG');
      const windows = [5, 7, 9, 11, 13, 15].map((step) => JSON.parse(results[step][0].text).window);
      assert.deepEqual(windows, [
        'Fixture confirmation',
        'Fixture nested confirmation',
        'Fixture confirmation',
        title,
        'Fixture file picker',
        title
      ]);
      const borders = [...fixtureOutput.matchAll(/^border: ([^\r\n]+)/gm)].map((match) => match[1]);
      assert.deepEqual(borders, [title, ...windows], fixtureOutput);
    } finally {
      pi?.kill();
      fixture.kill();
      await Promise.all([piExit, fixtureExit]);
      const resolved = await realpath(state);
      assert.ok(dirname(resolved) === temp && basename(resolved).startsWith('third-hand-rpc-'));
      await rm(resolved, { recursive: true, force: true });
    }
  }
);
