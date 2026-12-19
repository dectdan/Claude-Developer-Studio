// qwen-config-merge.mjs -- P13: the installer's upgrade step (Installer\cds-qwen-config.js) keeps every
// value of an existing qwen_config.json and adds only what is missing. Fake keys, a scratch folder.
//   node mcp-server\test\qwen-config-merge.mjs
import { spawnSync } from 'child_process';
import fs from 'fs';
import os from 'os';
import path from 'path';
import { fileURLToPath } from 'url';

const root = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const script = path.join(root, 'Installer', 'cds-qwen-config.js');
const template = path.join(root, 'mcp-server', 'qwen_config.template.json');
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'cds_p13_merge_'));
let passed = 0, failed = 0;
const check = (l, ok, d = '') => { if (ok) { passed++; console.log(`PASS  ${l}`); } else { failed++; console.log(`FAIL  ${l}${d ? `\n      ${d}` : ''}`); } };
const run = (cfg, log) => spawnSync(process.execPath, [script, 'merge', '--config', cfg, '--template', template, ...(log ? ['--log', log] : [])], { encoding: 'utf8', timeout: 20000 });
const KEY = 'sk-FAKE-1234567890';

try {
  // An old (pre-P13) config: user's keys, a chosen model, a changed route, a custom limit, an extra key of the user's.
  const old = {
    providers: {
      together: { api_key: KEY, base_url: 'https://api.together.xyz/v1/chat/completions', model: 'my/chosen-model', cost_in: 9, cost_out: 9, strength: 'mine' },
      openrouter: { api_key: KEY + 'x', base_url: 'https://openrouter.ai/api/v1/chat/completions', model: 'qwen/qwen4-max', cost_in: 1, cost_out: 2, strength: 'x' },
      custom: { api_key: 'k', model: 'm' },
    },
    routing_defaults: { code: 'openrouter', prose: 'deepinfra' },
    limits: { max_tokens_default: 2000, daily_budget_usd: 3 },
    log_path: 'C:/somewhere/usage.jsonl',
    my_note: 'keep me',
  };
  const f = path.join(dir, 'qwen_config.json'); const lg = path.join(dir, 'install.log');
  fs.writeFileSync(f, JSON.stringify(old, null, 2));
  let r = run(f, lg);
  const m = JSON.parse(fs.readFileSync(f, 'utf8'));
  check('exit 0', r.status === 0, r.stdout + r.stderr);
  check('keys, chosen models, prices, routes, limits, log_path and the user\'s own keys are all unchanged',
    m.providers.together.api_key === KEY && m.providers.openrouter.api_key === KEY + 'x' && m.providers.together.model === 'my/chosen-model' && m.providers.together.cost_in === 9 &&
    m.providers.custom.model === 'm' && m.routing_defaults.code === 'openrouter' && m.routing_defaults.prose === 'deepinfra' && m.limits.max_tokens_default === 2000 && m.limits.daily_budget_usd === 3 &&
    m.log_path === 'C:/somewhere/usage.jsonl' && m.my_note === 'keep me', JSON.stringify(m).replace(new RegExp(KEY, 'g'), '<key>'));
  check('missing things are added: config_version, mode_models (six empty), missing providers (empty key), missing routes and limits',
    m.config_version === 2 && Object.keys(m.mode_models).length === 6 && m.mode_models.code === '' && m.providers.groq && m.providers.groq.api_key === '' && m.routing_defaults.json === 'groq' && m.limits.timeout_ms === 120000 && m.limits.max_tokens_hard_cap === 16384);
  check('the old file is kept beside it (.bak-cds-...), with the old content', fs.readdirSync(dir).some(n => /^qwen_config\.json\.bak-cds-\d{8}-\d{6}$/.test(n)) &&
    JSON.parse(fs.readFileSync(path.join(dir, fs.readdirSync(dir).find(n => /\.bak-cds-/.test(n))), 'utf8')).my_note === 'keep me');
  check('the file has no BOM and no temp file is left', !fs.readFileSync(f).slice(0, 3).equals(Buffer.from([0xEF, 0xBB, 0xBF])) && !fs.readdirSync(dir).some(n => /tmp-cds/.test(n)));
  check('no key text in the console or the log', !(r.stdout + r.stderr + fs.readFileSync(lg, 'utf8')).includes('sk-FAKE'), r.stdout);

  // Second run: nothing to add, nothing written, no new backup.
  const before = fs.readdirSync(dir).length; const text = fs.readFileSync(f, 'utf8');
  r = run(f, lg);
  check('a second run changes nothing and makes no new backup', r.status === 0 && fs.readFileSync(f, 'utf8') === text && fs.readdirSync(dir).length === before && /nothing added/.test(r.stdout), r.stdout);

  // A newer version number is never lowered.
  const newer = { ...m, config_version: 7 }; fs.writeFileSync(f, JSON.stringify(newer));
  r = run(f); check('a higher config_version is kept', JSON.parse(fs.readFileSync(f, 'utf8')).config_version === 7);

  // Not JSON: untouched, exit 2.
  fs.writeFileSync(f, '{ "providers": { oops');
  r = run(f);
  check('a file that is not JSON is left untouched (exit 2)', r.status === 2 && fs.readFileSync(f, 'utf8') === '{ "providers": { oops', r.stdout);

  // Missing file: nothing.
  r = run(path.join(dir, 'none.json'));
  check('no config file: nothing to do (exit 0), nothing created', r.status === 0 && !fs.existsSync(path.join(dir, 'none.json')));

  // The template itself is valid and carries the new fields.
  const t = JSON.parse(fs.readFileSync(template, 'utf8'));
  check('the template is valid JSON with config_version 2, mode_models and five providers with empty keys',
    t.config_version === 2 && Object.keys(t.mode_models).join() === 'code,prose,json,fast,cheap,broad' && Object.keys(t.providers).length === 5 && Object.values(t.providers).every(p => p.api_key === ''));
} finally {
  fs.rmSync(dir, { recursive: true, force: true });
}
console.log(`\n${passed} passed, ${failed} failed`);
process.exit(failed ? 1 : 0);
