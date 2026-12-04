import { realpath, stat } from 'node:fs/promises';
import { win32 } from 'node:path';

export const expectations = ['present', 'absent', 'enabled', 'disabled', 'visible', 'hidden', 'value'];
export const maxWaitMs = 10_000;

const selectorKeys = ['automationId', 'name', 'role'];
const selectorSchema = Object.fromEntries(
  selectorKeys.map((key) => [key, { type: 'string', minLength: 1, maxLength: 512 }])
);
export const selectorParameter = {
  type: 'object',
  additionalProperties: false,
  minProperties: 1,
  properties: selectorSchema
};

export function readSelector(input) {
  if (!input || typeof input !== 'object' || Array.isArray(input)) throw new Error('Provide a control selector.');
  const entries = Object.entries(input);
  if (
    !entries.length ||
    entries.some(
      ([key, value]) =>
        !selectorKeys.includes(key) ||
        typeof value !== 'string' ||
        !value.trim() ||
        value.length > 512 ||
        value.includes('\0')
    )
  ) {
    throw new Error(
      'Select a control by its exact automationId, name, or role. Combine fields to make the match unique.'
    );
  }
  return Object.fromEntries(entries);
}

export function readExpectation(args) {
  const selector = readSelector(args.selector);
  const expect = args.expect ?? 'present';
  if (!expectations.includes(expect)) throw new Error('Choose a supported control expectation.');
  if (expect === 'value' && (typeof args.value !== 'string' || args.value.length > 8192 || args.value.includes('\0'))) {
    throw new Error('Provide the exact expected control value.');
  }
  const timeoutMs = args.operation === 'wait' ? (args.timeoutMs ?? 2500) : 0;
  if (!Number.isInteger(timeoutMs) || timeoutMs < 0 || timeoutMs > maxWaitMs)
    throw new Error('Wait timeout must be between 0 and 10000 ms.');
  return { selector, expect, value: expect === 'value' ? args.value : undefined, timeoutMs };
}

export async function resolveExecutable(input) {
  if (
    typeof input !== 'string' ||
    !/^[a-z]:[\\/]/i.test(input) ||
    /[:\0]/.test(input.slice(2)) ||
    win32.extname(input).toLowerCase() !== '.exe'
  ) {
    throw new Error('Provide an absolute path to a local Windows .exe file.');
  }
  const path = await realpath(input);
  if (!/^[a-z]:[\\/]/i.test(path) || /[:\0]/.test(path.slice(2)) || win32.extname(path).toLowerCase() !== '.exe') {
    throw new Error('The path must resolve to a local Windows .exe file.');
  }
  const info = await stat(path);
  if (!info.isFile()) throw new Error('The executable path must be a file.');
  const hash = createHash('sha256');
  for await (const chunk of createReadStream(path)) hash.update(chunk);
  return { path, digest: hash.digest('hex') };
}
import { createHash } from 'node:crypto';
import { createReadStream } from 'node:fs';
