// ai-delegate.mjs -- P13 checks for ai_delegate / qwen_generate / list_models in workbench.js.
// No network and no real key: the workbench runs with test\fixtures\mock-https.mjs (canned provider
// answers), a throwaway LOCALAPPDATA with a test qwen_config.json (fake keys), and nothing of the real
// install is read or written.   node mcp-server\test\ai-delegate.mjs
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';
import fs from 'fs';
import os from 'os';
import path from 'path';
import { fileURLToPath, pathToFileURL } from 'url';

const here = path.dirname(fileURLToPath(import.meta.url));
const server = path.join(here, '..', 'workbench.js');
const mock = pathToFileURL(path.join(here, 'fixtures', 'mock-https.mjs')).href;
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'cds_p13_ai_'));
const local = path.join(scratch, 'local');
const mcpDir = path.join(local, 'ClaudeDevStudio', 'mcp-server');
fs.mkdirSync(mcpDir, { recursive: true });
const logFile = path.join(scratch, 'usage.jsonl');
const mockLog = path.join(scratch, 'mock.jsonl');
const prov = (host, model, extra = {}) => ({ api_key: 'test-key-not-real', base_url: `https://${host}/v1/chat/completions`, model, cost_in: 2, cost_out: 2, ...extra });
const config = {
  providers: {
    together: prov('api.together.xyz', 'Qwen/Qwen3-Coder-480B-A35B-Instruct-FP8'),
    groq: { ...prov('api.groq.com', 'llama-3.3-70b-versatile'), api_key: '' },
    deepinfra: prov('api.deepinfra.com', 'meta-llama/Llama-3.3-70B-Instruct', { cost_in: 0.23, cost_out: 0.4 }),
    fireworks: { ...prov('api.fireworks.ai', 'accounts/fireworks/models/llama-v3p3-70b-instruct'), api_key: '' },
    openrouter: prov('openrouter.ai', 'qwen/qwen3.5-397b-a17b', { cost_in: 0.39, cost_out: 2.34 }),
  },
  routing_defaults: { code: 'together', prose: 'together', json: 'groq', fast: 'groq', cheap: 'deepinfra', broad: 'fireworks' },
  mode_models: { prose: 'meta-llama/Llama-3.3-70B-Instruct-Turbo' },
  limits: { max_tokens_default: 4096, max_tokens_hard_cap: 16384, daily_budget_usd: 10, timeout_ms: 20000 },
  log_path: logFile,
};
fs.writeFileSync(path.join(mcpDir, 'qwen_config.json'), JSON.stringify(config, null, 2));

let passed = 0, failed = 0;
const check = (label, ok, detail = '') => {
  if (ok) { passed++; console.log(`PASS  ${label}`); }
  else { failed++; console.log(`FAIL  ${label}${detail ? `\n      ${String(detail).split('\n').join('\n      ')}` : ''}`); }
};
const withTimeout = (p, ms, what) => Promise.race([p, new Promise((_, rej) => setTimeout(() => rej(new Error(`${what} took over ${ms / 1000} s`)), ms))]);

const client = new Client({ name: 'cds-p13', version: '1.0.0' });
const transport = new StdioClientTransport({
  command: process.execPath, args: ['--import', mock, server], stderr: 'ignore',
  env: { ...process.env, LOCALAPPDATA: local, CDS_MOCK_LOG: mockLog },
});
const call = async (name, args) => {
  const r = await withTimeout(client.callTool({ name, arguments: args }), 30000, name);
  return { text: r.content?.[0]?.text ?? '', isError: !!r.isError };
};
const mockCalls = () => (fs.existsSync(mockLog) ? fs.readFileSync(mockLog, 'utf8').trim().split('\n').filter(Boolean).map(l => JSON.parse(l)) : []);

try {
  await withTimeout(client.connect(transport), 20000, 'connect');
  const { tools } = await client.listTools();
  const names = tools.map(t => t.name);
  check('ai_delegate is listed, and qwen_generate stays as its old name', names.includes('ai_delegate') && names.includes('qwen_generate'), names.join(', '));
  const d = tools.find(t => t.name === 'ai_delegate');
  check('ai_delegate takes model and language', !!d.inputSchema.properties.model && !!d.inputSchema.properties.language);
  const size = Buffer.byteLength(JSON.stringify({ tools }), 'utf8');
  check(`tools/list stays small (${size} bytes)`, size < 7500);

  // list_models: search, limit, one price unit
  let r = await call('list_models', { provider: 'openrouter', search: 'qwen4' });
  check('list_models search finds the Qwen 4 models and says how many match', /2 of \d+ models match "qwen4"/.test(r.text) && /qwen\/qwen4-max/.test(r.text) && /qwen\/qwen4-35b-a3b/.test(r.text) && !/qwen3\.5/.test(r.text), r.text);
  check('OpenRouter prices are dollars per million tokens ($1.425/$4.275, not per token)', /qwen\/qwen4-max \(ctx:1000000\) \[\$1\.425\/\$4\.275 per M tokens\]/.test(r.text), r.text);
  r = await call('list_models', { provider: 'openrouter', search: 'filler', limit: 200 });
  check('limit: 200 shows 200 and says how many more', (r.text.match(/^  • /gm) || []).length === 200 && /and 100 more/.test(r.text), `${(r.text.match(/^  • /gm) || []).length} shown; ${r.text.slice(-120)}`);
  r = await call('list_models', { provider: 'openrouter' });
  check('default limit stays 30', (r.text.match(/^  • /gm) || []).length === 30 && !/image-maker/.test(r.text), (r.text.match(/^  • /gm) || []).length);
  r = await call('list_models', { provider: 'together' });
  check('Together prices are in the same unit ($2/$2 per M tokens) and image models are left out', /Qwen3-Coder-480B-A35B-Instruct-FP8 \(ctx:262144\) \[\$2\/\$2 per M tokens\]/.test(r.text) && !/FLUX/.test(r.text), r.text);
  r = await call('list_models', { provider: 'deepinfra' });
  check('DeepInfra prices come from its metadata, in the same unit; a TTS model is left out', /Llama-3\.3-70B-Instruct-Turbo \(ctx:131072\) \[\$0\.1\/\$0\.32 per M tokens\]/.test(r.text) && !/tts/.test(r.text), r.text);
  r = await call('list_models', { provider: 'groq' });
  check('a provider without a key says so', /No API key configured/.test(r.text), r.text);

  // ai_delegate
  r = await call('ai_delegate', { prompt: 'hi', mode: 'fast', provider: 'openrouter', model: 'qwen/qwen4-max' });
  check('a named model is used: the header names it, the cost is the provider\'s own figure',
    /^\[OPENROUTER \| qwen4-max \|/.test(r.text) && /\$0\.01230\]/.test(r.text) && !/est\./.test(r.text), r.text);
  check('OpenRouter is asked for its cost (usage.include) and the request named the model', mockCalls().some(c => c.post === 'openrouter.ai' && c.model === 'qwen/qwen4-max' && c.usage_include), JSON.stringify(mockCalls().slice(-2)));
  r = await call('qwen_generate', { prompt: 'hi', mode: 'fast', provider: 'openrouter' });
  check('the old name still works, and without model the provider\'s default runs', /^\[OPENROUTER \| qwen3\.5-397b-a17b \|/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'fast', provider: 'openrouter', model: 'bad/model' });
  check('a made-up model gives the provider\'s error message, not an empty answer', /^\[AiDelegate\] openrouter \/ bad\/model: bad\/model is not a valid model ID/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'code', provider: 'together', model: 'meta-llama/Llama-3.3-70B-Instruct-Turbo' });
  check('another model\'s price comes from the provider\'s list ($0.88/M: 1000 in + 500 out = $0.00132), not the config\'s',
    /\| \$0\.00132 list price\]/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'code', provider: 'together' });
  check('the default model of the provider is priced from the list too, and runs without a model argument', /Qwen3-Coder-480B-A35B-Instruct-FP8 \|/.test(r.text) && /\$0\.00300 list price\]/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'cheap', provider: 'deepinfra', model: 'meta-llama/Llama-3.3-70B-Instruct-Unlisted' });
  check('a model the list does not have is marked "est. at default price"', /est\. at default price\]/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'prose' });
  check('the mode\'s own default model (config mode_models) is used for its routed provider', /Llama-3\.3-70B-Instruct-Turbo \|/.test(r.text) && mockCalls().at(-1).model === 'meta-llama/Llama-3.3-70B-Instruct-Turbo', r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'prose', provider: 'openrouter' });
  check('...but not for another provider (a model id belongs to one provider)', /qwen3\.5-397b-a17b/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'code', provider: 'together', language: 'Rust' });
  check('code mode is language-neutral, or names the language the caller passes', /SYS:You are an expert software developer in Rust\./.test(r.text) && !/C#/.test(r.text), r.text);
  r = await call('ai_delegate', { prompt: 'hi', mode: 'code', provider: 'together' });
  check('...and says no language when none is given', /SYS:You are an expert software developer\. Return/.test(r.text) && !/C#|C\+\+/.test(r.text), r.text);

  const usage = fs.readFileSync(logFile, 'utf8').trim().split('\n').map(l => JSON.parse(l));
  check('the usage log names the model actually used', usage.some(u => u.model === 'qwen/qwen4-max') && usage.some(u => u.model === 'bad/model') === false && usage.every(u => u.model), JSON.stringify(usage.map(u => u.model)));
  const leaked = JSON.stringify(mockCalls()) + fs.readFileSync(logFile, 'utf8');
  check('no key text in the mock\'s record or the usage log', !/test-key-not-real/.test(leaked));
} catch (e) {
  failed++; console.log(`FAIL  test run: ${e.message}`);
} finally {
  try { await client.close(); } catch { /* ignore */ }
  try { fs.rmSync(scratch, { recursive: true, force: true }); } catch { /* ignore */ }
}
console.log(`\n${passed} passed, ${failed} failed`);
process.exit(failed ? 1 : 0);
