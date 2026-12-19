// cds-qwen-config.js -- brings an existing mcp-server\qwen_config.json up to the current template
// without touching what the user set (P13, 2026-12-19). Run by the installer on an upgrade, with the
// Node.js the installer installs:
//
//   node cds-qwen-config.js merge --config <qwen_config.json> --template <qwen_config.template.json> [--log <file>]
//
// Rules:
// - only keys the config LACKS are added (from the template, with the template's value); every value
//   that is there stays exactly as it is: API keys, the models the user chose, routing, limits,
//   log_path, even a value that differs from the template;
// - "config_version" is the one key that is raised to the template's, after the merge;
// - arrays are never merged; unknown keys the user added are kept;
// - when nothing is missing, the file is not written at all (no backup either);
// - otherwise the file is backed up first (<file>.bak-cds-YYYYMMDD-HHMMSS beside it), the new text is
//   written to a temp file and renamed over it; UTF-8, no BOM;
// - a file that is not valid JSON (or not an object) is left untouched: exit code 2.
// API keys are never written to --log or the console: the log names the keys that were added, never values.
//
// Exit codes: 0 done (or nothing to do), 1 error, 2 the config was not valid JSON (left untouched).

'use strict';
const fs = require('fs');
const path = require('path');

const isObj = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);

// Adds to `target` what `source` has and `target` lacks; returns the dotted names of the keys added.
function addMissing(target, source, prefix = '') {
  const added = [];
  for (const k of Object.keys(source)) {
    const name = prefix ? `${prefix}.${k}` : k;
    if (!(k in target)) { target[k] = JSON.parse(JSON.stringify(source[k])); added.push(name); }
    else if (isObj(target[k]) && isObj(source[k])) added.push(...addMissing(target[k], source[k], name));
  }
  return added;
}

function mergeConfig(existing, template) {
  const out = JSON.parse(JSON.stringify(existing));
  const added = addMissing(out, template);
  if (typeof template.config_version === 'number' && out.config_version !== template.config_version
      && !(typeof out.config_version === 'number' && out.config_version > template.config_version)) {
    if ('config_version' in existing) added.push('config_version (raised)');
    out.config_version = template.config_version;
  }
  return { merged: out, added };
}

function stamp() {
  const d = new Date(); const p = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`;
}

function main(argv) {
  const get = (f) => { const i = argv.indexOf(f); return i >= 0 ? argv[i + 1] : null; };
  const cfgPath = get('--config'), tplPath = get('--template'), logPath = get('--log');
  const log = (m) => {
    console.log(m);
    if (logPath) { try { fs.appendFileSync(logPath, `${new Date().toISOString()}  qwen_config: ${m}\n`, 'utf8'); } catch { /* ignore */ } }
  };
  if (argv[0] !== 'merge' || !cfgPath || !tplPath) { console.error('usage: node cds-qwen-config.js merge --config <file> --template <file> [--log <file>]'); return 1; }
  let template;
  try { template = JSON.parse(fs.readFileSync(tplPath, 'utf8').replace(/^﻿/, '')); }
  catch (e) { log(`cannot read the template ${tplPath}: ${e.message}`); return 1; }
  if (!fs.existsSync(cfgPath)) { log('no qwen_config.json: nothing to merge.'); return 0; }
  let existing;
  try { existing = JSON.parse(fs.readFileSync(cfgPath, 'utf8').replace(/^﻿/, '')); }
  catch (e) { log(`qwen_config.json is not valid JSON (${e.message}): left as it is.`); return 2; }
  if (!isObj(existing)) { log('qwen_config.json is not a JSON object: left as it is.'); return 2; }

  const { merged, added } = mergeConfig(existing, template);
  if (!added.length) { log('qwen_config.json is current: nothing added.'); return 0; }
  try {
    const bak = `${cfgPath}.bak-cds-${stamp()}`;
    fs.copyFileSync(cfgPath, bak);
    const tmp = `${cfgPath}.tmp-cds`;
    fs.writeFileSync(tmp, JSON.stringify(merged, null, 2), { encoding: 'utf8' });
    fs.renameSync(tmp, cfgPath);
    log(`qwen_config.json: kept every value, added ${added.length} new field${added.length === 1 ? '' : 's'} (${added.slice(0, 12).join(', ')}${added.length > 12 ? ', ...' : ''}); the old file is ${path.basename(bak)}.`);
    return 0;
  } catch (e) {
    log(`could not update qwen_config.json: ${e.message}`);
    return 1;
  }
}

if (require.main === module) process.exit(main(process.argv.slice(2)));
module.exports = { mergeConfig, addMissing };
