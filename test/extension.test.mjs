import assert from 'node:assert/strict';
import { mkdtemp, rm, rmdir, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { register } from '../src/index.js';

const target = { handle: '1', pid: 7, started: '638000000000000000', thread: 8, title: 'Fixture', app: 'fixture' };
const dialog = { ...target, handle: '2', title: 'Confirm changes' };

function fixture(mode = 'tui', localRpc = false, actionResult = { message: 'verified', verified: true }) {
  const commands = new Map();
  const events = new Map();
  const requests = [];
  const dialogs = [];
  const marks = [];
  let confirmForeground = true;
  let onConfirm;
  let onRequest;
  let active = target;
  let tool;
  register(
    {
      on: (name, handler) => events.set(name, handler),
      registerCommand: (name, command) => commands.set(name, command.handler),
      registerTool: (registration) => {
        tool = registration;
      }
    },
    async (request) => {
      requests.push(request);
      await onRequest?.(request);
      if (request.operation === 'list') return [target];
      if (request.operation === 'launch' || request.operation === 'launch_exe') return target;
      if (request.expected && request.expected.handle !== active.handle) return { changed: true };
      const observed = (value) => ({ target: active, value });
      if (request.operation === 'check')
        return observed({
          matched: request.expect === 'present',
          message: 'observed',
          control: { id: '42.1', automationId: 'message' }
        });
      if (request.operation === 'inspect')
        return observed([{ id: '42.1', role: 'Edit', value: 'sample', actions: ['set_text'] }]);
      if (request.operation === 'capture')
        return observed({ image: 'image', width: 100, height: 75, windowWidth: 200, windowHeight: 150 });
      if (request.operation === 'foreground')
        return observed({ message: 'delivered', delivered: true, restored: true });
      return observed(actionResult);
    },
    'win32',
    localRpc,
    async (window, signal) => marks.push({ window, signal })
  );
  const ctx = {
    mode,
    hasUI: true,
    ui: {
      notify() {},
      async confirm(title) {
        dialogs.push(title);
        await onConfirm?.();
        return confirmForeground;
      },
      select(title, options) {
        dialogs.push(title);
        return options[0];
      }
    }
  };
  return {
    tool: (args) => tool.execute('id', args, undefined, undefined, ctx),
    onConfirm: (handler) => {
      onConfirm = handler;
    },
    onRequest: (handler) => {
      onRequest = handler;
    },
    setActive: (window) => {
      active = window;
    },
    attach: () => commands.get('windows-attach')('', ctx),
    launch: () => tool.execute('id', { operation: 'launch', app: 'Character Map' }, undefined, undefined, ctx),
    inspect: () => tool.execute('id', { operation: 'inspect' }, undefined, undefined, ctx),
    capture: () => tool.execute('id', { operation: 'capture' }, undefined, undefined, ctx),
    gesture: (args) => tool.execute('id', { operation: 'foreground', ...args }, undefined, undefined, ctx),
    declineForeground: () => {
      confirmForeground = false;
    },
    act: (ref) =>
      tool.execute('id', { operation: 'act', action: 'set_text', ref, value: 'sample' }, undefined, undefined, ctx),
    end: () => events.get('agent_end')(),
    requests,
    dialogs,
    marks
  };
}

test('one approved window and one fresh reference constrain a mutation', async () => {
  const f = fixture();
  assert.equal((await f.inspect()).isError, true);
  assert.deepEqual(f.requests, []);
  await f.attach();
  const first = JSON.parse((await f.inspect()).content[0].text).controls[0].ref;
  const second = JSON.parse((await f.inspect()).content[0].text).controls[0].ref;
  assert.equal((await f.act(first)).isError, true);
  assert.equal((await f.act(second)).isError, false);
  assert.deepEqual(f.requests.at(-1), {
    operation: 'act',
    window: target,
    expected: target,
    id: '42.1',
    action: 'set_text',
    value: 'sample'
  });
  assert.equal((await f.act(second)).isError, true);
  f.end();
  assert.equal((await f.inspect()).isError, true);
});

test('a dialog transition invalidates references and coordinates without revoking the root approval', async () => {
  const f = fixture();
  await f.attach();
  const root = JSON.parse((await f.inspect()).content[0].text);
  await f.capture();
  f.setActive(dialog);
  assert.match((await f.act(root.controls[0].ref)).content[0].text, /active window changed/);
  const observed = JSON.parse((await f.inspect()).content[0].text);
  assert.equal(observed.window, dialog.title);
  assert.match((await f.gesture({ gesture: 'click', x: 1, y: 1 })).content[0].text, /capture/i);
  await f.capture();
  f.onConfirm(() => f.setActive(target));
  assert.match((await f.gesture({ gesture: 'click', x: 1, y: 1 })).content[0].text, /active window changed/);
  assert.equal(f.requests.at(-1).expected, dialog);
  assert.equal(f.requests.at(-1).window, target);
  const restored = JSON.parse((await f.inspect()).content[0].text);
  assert.equal(restored.window, target.title);
  assert.equal((await f.act(observed.controls[0].ref)).isError, true);
  assert.equal((await f.act(restored.controls[0].ref)).isError, false);
});

test('selectors drive assertions and bounded waits without leaking runtime IDs', async () => {
  const f = fixture();
  const selector = { automationId: 'message' };
  await f.attach();
  const result = await f.tool({ operation: 'assert', selector });
  assert.equal(result.isError, false);
  assert.deepEqual(JSON.parse(result.content[0].text).control, { automationId: 'message' });
  assert.equal(f.requests.at(-1).timeoutMs, 0);
  assert.equal(
    (await f.tool({ operation: 'wait', selector, expect: 'value', value: 'ready', timeoutMs: 200 })).isError,
    true
  );
  assert.deepEqual(f.requests.at(-1), {
    operation: 'check',
    window: target,
    selector,
    expect: 'value',
    value: 'ready',
    timeoutMs: 200
  });
  assert.equal((await f.tool({ operation: 'assert', selector: {} })).isError, true);
  assert.equal((await f.tool({ operation: 'act', selector, action: 'set_text', value: 'ready' })).isError, false);
  assert.deepEqual(f.requests.at(-1).selector, selector);
});

test('a failed check can return a screenshot and a read-only control summary', async () => {
  const f = fixture();
  const selector = { automationId: 'message' };
  await f.attach();
  await f.tool({ operation: 'assert', selector, evidence: true });
  assert.deepEqual(
    f.requests.map(({ operation }) => operation),
    ['list', 'check']
  );
  await f.tool({ operation: 'assert', selector, expect: 'hidden' });
  assert.deepEqual(
    f.requests.map(({ operation }) => operation),
    ['list', 'check', 'check']
  );

  const result = await f.tool({ operation: 'assert', selector, expect: 'hidden', evidence: true });
  assert.equal(result.isError, true);
  const report = JSON.parse(result.content[0].text);
  assert.equal(report.matched, false);
  assert.deepEqual(report.evidence.controls, [{ role: 'Edit' }]);
  assert.deepEqual(result.content[1], { type: 'image', data: 'image', mimeType: 'image/png' });
  assert.ok(f.requests.slice(-3).every(({ window }) => window === target));
  assert.match((await f.gesture({ gesture: 'click', x: 1, y: 1 })).content[0].text, /capture/i);
});

test('a failed diagnostic preserves the check outcome and approval, while revocation discards evidence', async () => {
  const f = fixture();
  const check = { operation: 'wait', selector: { name: 'sample' }, expect: 'enabled', evidence: true };
  await f.attach();
  f.onRequest(({ operation }) => {
    if (operation === 'capture') throw new Error('Screenshot unavailable');
  });
  const result = await f.tool(check);
  const report = JSON.parse(result.content[0].text);
  assert.equal(result.isError, true);
  assert.equal(report.message, 'observed');
  assert.match(report.evidence.screenshotError, /Screenshot unavailable/);
  assert.equal((await f.inspect()).isError, false);

  f.onRequest(({ operation }) => {
    if (operation === 'capture') f.end();
  });
  const revoked = await f.tool(check);
  assert.deepEqual(revoked.content, [{ type: 'text', text: 'Window approval ended.' }]);
});

test(
  'development launches approve the exact file and reject a replaced build',
  { skip: process.platform !== 'win32' },
  async () => {
    const folder = await mkdtemp(join(tmpdir(), 'third-hand-test-'));
    const path = join(folder, 'build.exe');
    try {
      await writeFile(path, 'fixture');
      const f = fixture('rpc', true);
      f.onConfirm(() => writeFile(path, 'replacement build'));
      assert.match((await f.tool({ operation: 'launch_exe', path })).content[0].text, /changed after approval/);
      assert.deepEqual(f.requests, []);
      f.onConfirm(undefined);
      assert.equal((await f.tool({ operation: 'launch_exe', path })).isError, false);
      assert.match(f.dialogs.at(-1), /^piframe-local:Launch and control/);
      assert.equal(f.requests.at(-1).operation, 'launch_exe');
      assert.match(f.requests.at(-1).path, /build\.exe$/i);
    } finally {
      await rm(path, { force: true });
      await rmdir(folder);
    }
  }
);

test('foreground gestures require separate local approval and a fresh screenshot', async () => {
  const f = fixture('rpc', true);
  await f.attach();
  const click = { gesture: 'click', x: 5, y: 7 };
  assert.equal((await f.gesture(click)).isError, true);
  await f.capture();
  assert.equal((await f.gesture({ ...click, x: 100 })).isError, true);
  assert.equal((await f.gesture(click)).isError, false);
  assert.match(f.dialogs.at(-1), /^piframe-local:Allow foreground click/);
  assert.deepEqual(f.requests.at(-1), {
    operation: 'foreground',
    window: target,
    expected: target,
    ...click,
    toX: undefined,
    toY: undefined,
    amount: undefined,
    capture: { width: 100, height: 75, windowWidth: 200, windowHeight: 150 }
  });
  assert.match((await f.gesture(click)).content[0].text, /Inspect or capture/);
  await f.capture();
  f.declineForeground();
  assert.equal((await f.gesture(click)).isError, true);
  assert.equal(f.requests.filter((request) => request.operation === 'foreground').length, 1);
});

test('foreground fallback waits for observation after an unverified background action', async () => {
  const f = fixture('tui', false, { message: 'maybe delivered', verified: false });
  await f.attach();
  const ref = JSON.parse((await f.inspect()).content[0].text).controls[0].ref;
  assert.equal((await f.act(ref)).isError, true);
  assert.match((await f.gesture({ gesture: 'text', value: 'sample' })).content[0].text, /Inspect or capture/);
  await f.inspect();
  assert.equal((await f.gesture({ gesture: 'key', value: 'Alt+Tab' })).isError, true);
  assert.equal((await f.gesture({ gesture: 'text', value: 'sample' })).isError, false);
});

test('RPC requires host opt-in and marks the approval as local', async () => {
  const remote = fixture('rpc');
  await remote.attach();
  assert.equal((await remote.inspect()).isError, true);
  assert.deepEqual(remote.requests, []);
  const local = fixture('rpc', true);
  await local.attach();
  assert.match(local.dialogs[0], /^piframe-local:/);
  assert.equal((await local.inspect()).isError, false);
});

test('unexpected foreground activation revokes approval immediately', async () => {
  const f = fixture('tui', false, { message: 'Foreground changed', foregroundChanged: true });
  await f.attach();
  const ref = JSON.parse((await f.inspect()).content[0].text).controls[0].ref;
  assert.equal((await f.act(ref)).isError, true);
  assert.equal((await f.inspect()).isError, true);
});

test('a launched window is marked and usable without a separate attach dialog', async () => {
  const f = fixture();
  assert.equal((await f.launch()).isError, false);
  assert.deepEqual(f.requests, [{ operation: 'launch', app: 'Character Map' }]);
  assert.deepEqual(f.dialogs, []);
  assert.equal(f.marks[0].window, target);
  assert.equal((await f.inspect()).isError, false);
  f.end();
  assert.equal(f.marks[0].signal.aborted, true);
  assert.equal((await f.inspect()).isError, true);
});
