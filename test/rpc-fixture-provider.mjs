import { createAssistantMessageEventStream } from '@earendil-works/pi-ai';

const selector = { name: 'Example text', role: 'Edit' };
const value = 'RPC assertion café';
const invoke = (selector) => ({ operation: 'act', action: 'invoke', selector: { role: 'Button', ...selector } });
const inspect = { operation: 'inspect' };
const steps = [
  inspect,
  { operation: 'act', action: 'set_text', selector, value },
  { operation: 'assert', selector, expect: 'value', value },
  { operation: 'assert', selector, expect: 'value', value: 'deliberately wrong', evidence: true },
  invoke({ name: 'Open confirmation' }),
  inspect,
  invoke({ name: 'Open nested' }),
  inspect,
  invoke({ name: 'OK' }),
  inspect,
  invoke({ name: 'Finish confirmation' }),
  inspect,
  invoke({ name: 'Open picker' }),
  inspect,
  invoke({ automationId: '2' }),
  inspect
];

export default function fixture(pi) {
  let phase = 0;
  const cost = { input: 0, output: 0, cacheRead: 0, cacheWrite: 0 };
  pi.registerProvider('local-fixture', {
    baseUrl: 'http://127.0.0.1',
    apiKey: 'fixture',
    api: 'local-fixture-api',
    models: [
      { id: 'smoke', name: 'Smoke', reasoning: false, input: ['text'], contextWindow: 32000, maxTokens: 1024, cost }
    ],
    streamSimple(model) {
      const step = steps[phase++];
      const stream = createAssistantMessageEventStream();
      const message = {
        role: 'assistant',
        content: step
          ? [{ type: 'toolCall', id: `call_${phase}`, name: 'pi_third_hand', arguments: step }]
          : [{ type: 'text', text: 'Done' }],
        api: model.api,
        provider: model.provider,
        model: model.id,
        usage: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0, totalTokens: 0, cost: { ...cost, total: 0 } },
        stopReason: step ? 'toolUse' : 'stop',
        timestamp: Date.now()
      };
      stream.push({ type: 'done', reason: message.stopReason, message });
      stream.end();
      return stream;
    }
  });
}
