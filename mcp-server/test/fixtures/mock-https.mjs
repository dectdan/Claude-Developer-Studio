// Test-only (P13): loaded with `node --import` into the workbench. Answers the AI providers' https
// calls from canned data, so no network, no real key and no cost. Records what was asked (never the
// key itself, only whether one was sent) in the file named by CDS_MOCK_LOG.
import https from 'https';
import fs from 'fs';
import { EventEmitter } from 'events';

const LOG = process.env.CDS_MOCK_LOG;
const note = (o) => { if (LOG) fs.appendFileSync(LOG, JSON.stringify(o) + '\n'); };

const LISTS = {
  'openrouter.ai': { data: [
    { id: 'qwen/qwen4-max', context_length: 1000000, pricing: { prompt: '0.000001425', completion: '0.000004275' }, architecture: { output_modalities: ['text'] } },
    { id: 'qwen/qwen4-35b-a3b', context_length: 1048576, pricing: { prompt: '0.0000002', completion: '0.0000008' }, architecture: { output_modalities: ['text'] } },
    { id: 'qwen/qwen3.5-397b-a17b', context_length: 262144, pricing: { prompt: '0.00000039', completion: '0.00000234' }, architecture: { output_modalities: ['text'] } },
    { id: 'someone/image-maker', context_length: 4096, pricing: { prompt: '0.000001', completion: '0.000001' }, architecture: { output_modalities: ['image'] } },
    ...Array.from({ length: 300 }, (_, i) => ({ id: `filler/model-${i}`, context_length: 8192, pricing: { prompt: '0.000001', completion: '0.000002' }, architecture: { output_modalities: ['text'] } })),
  ] },
  'api.together.xyz': [
    { id: 'Qwen/Qwen3-Coder-480B-A35B-Instruct-FP8', type: 'chat', context_length: 262144, pricing: { input: 2, output: 2 } },
    { id: 'meta-llama/Llama-3.3-70B-Instruct-Turbo', type: 'chat', context_length: 131072, pricing: { input: 0.88, output: 0.88 } },
    { id: 'black-forest-labs/FLUX.1-schnell', type: 'image', pricing: { input: 0, output: 0 } },
  ],
  'api.deepinfra.com': { data: [
    { id: 'meta-llama/Llama-3.3-70B-Instruct-Turbo', object: 'model', metadata: { context_length: 131072, tags: ['chat'], pricing: { input_tokens: 0.1, output_tokens: 0.32 } } },
    { id: 'inworld-ai/realtime-tts-2', object: 'model', metadata: { tags: ['tts'], pricing: { input_characters: 35 } } },
  ] },
};

https.request = (options, cb) => {
  const host = options.hostname;
  const req = new EventEmitter();
  let body = '';
  req.write = (c) => { body += c; };
  req.destroy = () => {};
  req.setTimeout = () => req;
  req.end = () => setImmediate(() => {
    const res = new EventEmitter();
    res.statusCode = 200;
    let payload;
    if (options.method === 'GET') {
      note({ get: host + options.path, key: /Bearer \S+/.test(options.headers?.Authorization || '') });
      payload = LISTS[host] ? JSON.stringify(LISTS[host]) : '{"error":"nope"}';
    } else {
      const b = JSON.parse(body);
      note({ post: host, model: b.model, usage_include: !!(b.usage && b.usage.include), key: /Bearer \S+/.test(options.headers?.Authorization || '') });
      const system = b.messages?.[0]?.content || '';
      if (b.model === 'bad/model') payload = JSON.stringify({ error: { message: `${b.model} is not a valid model ID`, code: 400 } });
      else payload = JSON.stringify({
        model: b.model, choices: [{ message: { content: `SYS:${system}` } }],
        usage: { prompt_tokens: 1000, completion_tokens: 500, ...(host === 'openrouter.ai' && b.usage?.include ? { cost: 0.0123 } : {}) },
      });
    }
    cb(res);
    res.emit('data', payload);
    res.emit('end');
  });
  return req;
};
