// ai-models.js -- the model catalogs of the five AI providers behind ai_delegate (qwen_generate),
// list_models and the tray app's "Configure AI Keys" window (P13, 2026-12-19).
//
// What it does:
//   fetchModels(provider, apiKey)   the provider's live model list, in one shape:
//                                   { id, context, chat, inPerM, outPerM }  (prices: dollars per
//                                   million tokens, null when the provider doesn't publish them)
//   lookupPrice(provider, key, id)  the price of one model from that list (cached for 6 hours)
//   priceText(m)                    "$0.14/$0.28 per M tokens"
//
// Providers publish prices in different units (Together: $/M tokens; OpenRouter: $/token as text;
// DeepInfra: $/M tokens under metadata.pricing; Groq and Fireworks: none). Everything here is
// normalized to dollars per million tokens. The same normalization is mirrored in the tray app
// (ClaudeDevStudio.UI\Program.cs, ModelCatalog) so both show the same numbers.

import https from 'https';

export const PROVIDER_LIST = {
  together:   'https://api.together.xyz/v1/models',
  groq:       'https://api.groq.com/openai/v1/models',
  deepinfra:  'https://api.deepinfra.com/v1/openai/models',
  fireworks:  'https://api.fireworks.ai/inference/v1/models',
  openrouter: 'https://openrouter.ai/api/v1/models',
};

const num = (v) => { const n = typeof v === 'string' ? parseFloat(v) : v; return Number.isFinite(n) ? n : null; };
const perM = (v, factor) => { const n = num(v); return n === null ? null : n * factor; };

// One entry of a provider's list -> { id, context, chat, inPerM, outPerM }
export function normalizeModel(provider, m) {
  const id = m.id || m.modelId || m.model_name || 'unknown';
  const meta = m.metadata && typeof m.metadata === 'object' ? m.metadata : {};
  const context = num(m.context_length ?? m.context_window ?? meta.context_length);
  let inPerM = null, outPerM = null, chat = true;
  if (provider === 'openrouter') {                       // $ per token, as text
    inPerM = perM(m.pricing?.prompt, 1e6); outPerM = perM(m.pricing?.completion, 1e6);
    const out = m.architecture?.output_modalities;
    if (Array.isArray(out) && !out.includes('text')) chat = false;
  } else if (provider === 'together') {                  // $ per million tokens
    inPerM = perM(m.pricing?.input, 1); outPerM = perM(m.pricing?.output, 1);
    if (m.type && !['chat', 'language', 'model'].includes(m.type)) chat = false;
  } else if (provider === 'deepinfra') {                 // $ per million tokens, in metadata.pricing
    const p = meta.pricing || {};
    inPerM = perM(p.input_tokens, 1); outPerM = perM(p.output_tokens, 1);
    const tags = Array.isArray(meta.tags) ? meta.tags : null;
    if (tags && !tags.some(t => ['chat', 'text-generation', 'text', 'llm'].includes(t))) chat = false;
  } else {                                               // groq, fireworks: no prices in the list
    if (m.type && !['chat', 'language', 'model'].includes(m.type)) chat = false;
  }
  return { id: String(id), context, chat, inPerM, outPerM };
}

export function parseModelList(provider, body) {
  const parsed = typeof body === 'string' ? JSON.parse(body) : body;
  const arr = Array.isArray(parsed) ? parsed : (parsed?.data || []);
  return (Array.isArray(arr) ? arr : []).map(m => normalizeModel(provider, m));
}

const fmt = (n) => String(Math.round(n * 10000) / 10000);
export function priceText(m) {
  if (m.inPerM === null || m.outPerM === null) return '';
  return `$${fmt(m.inPerM)}/$${fmt(m.outPerM)} per M tokens`;
}

export function fetchModels(provider, apiKey, timeoutMs = 15000) {
  return new Promise((resolve) => {
    const url = PROVIDER_LIST[provider];
    if (!url) return resolve({ error: 'Unknown provider' });
    if (!apiKey) return resolve({ error: 'No API key configured' });
    const u = new URL(url);
    const req = https.request({ hostname: u.hostname, path: u.pathname, method: 'GET', headers: { Authorization: `Bearer ${apiKey}` }, timeout: timeoutMs }, (res) => {
      let data = '';
      res.on('data', c => data += c);
      res.on('end', () => {
        if (res.statusCode && res.statusCode >= 400) return resolve({ error: `HTTP ${res.statusCode}` });
        try { resolve({ models: parseModelList(provider, data) }); }
        catch (e) { resolve({ error: `Parse error: ${e.message}` }); }
      });
    });
    req.on('error', e => resolve({ error: e.message }));
    req.on('timeout', () => { req.destroy(); resolve({ error: 'Timed out' }); });
    req.end();
  });
}

// One model's price from the provider's list; the list is cached for 6 hours per provider and
// key (the key itself is never stored in the cache's name or anywhere on disk).
const CACHE_MS = 6 * 3600 * 1000;
const cache = new Map();   // provider -> { at, keyTail, byId }
export async function lookupPrice(provider, apiKey, modelId, fetcher = fetchModels) {
  if (!['openrouter', 'together', 'deepinfra'].includes(provider)) return null;   // they publish prices
  let c = cache.get(provider);
  if (!c || Date.now() - c.at > CACHE_MS || c.keyTail !== String(apiKey).slice(-4)) {
    const r = await fetcher(provider, apiKey, 8000);
    if (r.error) return null;
    c = { at: Date.now(), keyTail: String(apiKey).slice(-4), byId: new Map(r.models.map(m => [m.id, m])) };
    cache.set(provider, c);
  }
  const m = c.byId.get(modelId);
  return m && m.inPerM !== null && m.outPerM !== null ? { inPerM: m.inPerM, outPerM: m.outPerM } : null;
}

export function clearPriceCache() { cache.clear(); }
