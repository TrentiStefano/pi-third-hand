import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';
import test from 'node:test';
import { markWindow, windows as requestWindows } from '../src/windows.js';
import { resolveExecutable } from '../src/testing.js';

const enabled = process.platform === 'win32' && process.env.PI_THIRD_HAND_TEST_WINDOWS === '1';
const foregroundEnabled = process.platform === 'win32' && process.env.PI_THIRD_HAND_TEST_FOREGROUND === '1';

async function windows(request) {
  const reply = await requestWindows(request);
  if (!request.window) return reply;
  assert.equal(reply.changed, undefined, 'the test window stayed active');
  return reply.value;
}

test(
  'read, capture and edit a covered Windows form without changing the foreground',
  { skip: !enabled, timeout: 70000 },
  async () => {
    const title = `Pi Third Hand test ${process.pid}`;
    const fixture = spawn(
      'powershell.exe',
      [
        '-NoProfile',
        '-NonInteractive',
        '-Sta',
        '-File',
        fileURLToPath(new URL('./fixture.ps1', import.meta.url)),
        title
      ],
      { windowsHide: true }
    );
    const exit = once(fixture, 'close');
    try {
      const [ready] = await Promise.race([once(fixture.stdout, 'data'), exit]);
      assert.match(String(ready), /ready/);
      const window = (await windows({ operation: 'list' })).find((item) => item.title === title);
      assert.ok(window, 'the disposable window is available');
      const before = await windows({ operation: 'inspect', window });
      const editor = before.find((item) => item.name === 'Example text' && item.actions.includes('set_text'));
      assert.ok(editor, 'the covered edit control exposes a background action');
      const { image } = await windows({ operation: 'capture', window });
      assert.equal(Buffer.from(image, 'base64').subarray(1, 4).toString(), 'PNG');
      const sample = 'background sample – café';
      const result = await windows({ operation: 'act', window, action: 'set_text', id: editor.id, value: sample });
      assert.equal(result.foregroundChanged, false, result.message);
      assert.equal(result.verified, true, result.message);
      const after = await windows({ operation: 'inspect', window });
      assert.equal(after.find((item) => item.name === 'Example text').value, sample);
      const button = after.find((item) => item.name === 'Set sample' && item.actions.includes('invoke'));
      assert.ok(button, 'the covered button exposes a background action');
      const click = await windows({ operation: 'act', window, action: 'invoke', id: button.id });
      assert.equal(click.foregroundChanged, false, click.message);
      assert.equal(click.uncertain, false, click.message);
      const afterClick = await windows({ operation: 'inspect', window });
      assert.equal(afterClick.find((item) => item.name === 'Example text').value, 'button was invoked');
      const selector = { name: 'Example text', role: 'Edit' };
      const check = await windows({
        operation: 'check',
        window,
        selector,
        expect: 'value',
        value: 'button was invoked',
        timeoutMs: 0
      });
      assert.equal(check.matched, true, check.message);
      assert.equal(check.control.visible, true);
      const missing = await windows({
        operation: 'check',
        window,
        selector,
        expect: 'value',
        value: 'missing',
        timeoutMs: 200
      });
      assert.equal(missing.matched, false);
      assert.match(missing.message, /Timed out/);
      const replaced = await windows({
        operation: 'act',
        window,
        selector,
        action: 'set_text',
        value: 'selected directly'
      });
      assert.equal(replaced.verified, true, replaced.message);
      const ambiguous = await windows({ operation: 'act', window, selector: { role: 'Button' }, action: 'invoke' });
      assert.equal(ambiguous.refused, true, ambiguous.message);
      assert.match(ambiguous.message, /multiple controls/);
      const triggered = await windows({ operation: 'act', window, selector: { name: 'Set later' }, action: 'invoke' });
      assert.equal(triggered.uncertain || triggered.refused || triggered.foregroundChanged, false, triggered.message);
      const eventual = await windows({
        operation: 'check',
        window,
        selector,
        expect: 'value',
        value: 'delayed value',
        timeoutMs: 6000
      });
      assert.equal(eventual.matched, true, eventual.message);
      await assert.rejects(
        windows({ operation: 'inspect', window: { ...window, started: '0' } }),
        /approved window changed/
      );
    } finally {
      fixture.kill();
      await exit;
    }
  }
);

test(
  'type and drag in a WPF window, then restore the previous foreground',
  { skip: !foregroundEnabled, timeout: 90000 },
  async () => {
    const fixture = spawn(
      'powershell.exe',
      [
        '-NoProfile',
        '-NonInteractive',
        '-Sta',
        '-File',
        fileURLToPath(new URL('./foreground-fixture.ps1', import.meta.url))
      ],
      { windowsHide: true }
    );
    let output = '';
    fixture.stdout.on('data', (data) => {
      output += data;
    });
    fixture.stderr.on('data', (data) => {
      output += data;
    });
    const [code] = await once(fixture, 'close');
    assert.equal(code, 0, output);
    assert.match(output, /WPF foreground text, drag, focus restoration, and pointer restoration passed/);
  }
);

test('launch and mark a new window from its executable path', { skip: !enabled }, async (t) => {
  const apps = await windows({ operation: 'list_apps' });
  const app = 'Character Map';
  if (!apps.includes(app)) return t.skip('Character Map is unavailable.');
  const before = await windows({ operation: 'list' });
  if (before.some((item) => item.app.toLowerCase() === 'charmap'))
    return t.skip('Character Map already has an open window.');
  const path = join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'charmap.exe');
  const executable = await resolveExecutable(path);
  await assert.rejects(
    windows({ operation: 'launch_exe', ...executable, digest: '0'.repeat(64) }),
    /changed after approval/
  );
  const window = await windows({ operation: 'launch_exe', ...executable });
  const controller = new AbortController();
  try {
    assert.equal(window.app.toLowerCase(), 'charmap');
    assert.ok(before.every((item) => item.pid !== window.pid));
    await markWindow(window, controller.signal, () => controller.abort());
    const controls = await windows({ operation: 'inspect', window });
    assert.ok(
      controls.some((item) => item.actions.length),
      'the launched window is actionable'
    );
    assert.equal(controller.signal.aborted, false, 'the border stayed active through inspection');
  } finally {
    controller.abort();
    try {
      process.kill(window.pid);
    } catch (error) {
      if (error.code !== 'ESRCH') throw error;
    }
  }
});
