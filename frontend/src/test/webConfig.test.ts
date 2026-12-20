import { describe, expect, it } from 'vitest';
import webConfigXml from '../../public/web.config?raw';

const document = new DOMParser().parseFromString(webConfigXml, 'application/xml');

describe('public/web.config (IIS)', () => {
  it('is well-formed XML', () => {
    expect(document.querySelector('parsererror')).toBeNull();
  });

  it('rewrites client routes to index.html but never real files, assets or config.json', () => {
    const rule = document.querySelector('rewrite > rules > rule');
    expect(rule?.getAttribute('stopProcessing')).toBe('true');
    expect(rule?.querySelector('action')?.getAttribute('type')).toBe('Rewrite');
    expect(rule?.querySelector('action')?.getAttribute('url')).toBe('/index.html');

    const conditions = [...(rule?.querySelectorAll('conditions > add') ?? [])].map((add) => ({
      input: add.getAttribute('input'),
      matchType: add.getAttribute('matchType'),
      pattern: add.getAttribute('pattern'),
      negate: add.getAttribute('negate'),
    }));
    expect(conditions).toContainEqual({ input: '{REQUEST_FILENAME}', matchType: 'IsFile', pattern: null, negate: 'true' });
    expect(conditions).toContainEqual({ input: '{REQUEST_FILENAME}', matchType: 'IsDirectory', pattern: null, negate: 'true' });

    // Paths under /assets and any path ending in an extension (config.json, favicon.svg...) are not rewritten.
    const patterns = conditions.filter((c) => c.negate === 'true' && c.pattern !== null).map((c) => new RegExp(c.pattern ?? ''));
    const rewritten = (path: string) => patterns.every((pattern) => !pattern.test(path));
    expect(rewritten('/orders/ORD-2026-00001')).toBe(true);
    expect(rewritten('/')).toBe(true);
    expect(rewritten('/config.json')).toBe(false);
    expect(rewritten('/assets/missing-abc123.js')).toBe(false);
    expect(rewritten('/favicon.svg')).toBe(false);
  });

  it('serves config.json with no-store', () => {
    const config = document.querySelector('location[path="config.json"]');
    expect(config?.querySelector('clientCache')?.getAttribute('cacheControlMode')).toBe('NoControl');
    expect(config?.querySelector('customHeaders > add[name="Cache-Control"]')?.getAttribute('value')).toBe('no-store');
  });

  it('does not cache index.html, and caches only /assets as immutable', () => {
    const siteWide = [...document.getElementsByTagName('clientCache')].find((element) => element.closest('location') === null);
    expect(siteWide?.getAttribute('cacheControlMode')).toBe('DisableCache');

    const assets = document.querySelector('location[path="assets"]');
    expect(assets?.querySelector('clientCache')?.getAttribute('cacheControlMode')).toBe('NoControl');
    expect(assets?.querySelector('customHeaders > add[name="Cache-Control"]')?.getAttribute('value')).toBe(
      'public, max-age=31536000, immutable',
    );
  });

  it('maps .json to application/json so config.json is served correctly', () => {
    expect(document.querySelector('mimeMap[fileExtension=".json"]')?.getAttribute('mimeType')).toBe('application/json');
  });

  // T32 hardening.
  const siteHeader = (name: string) =>
    [...document.querySelectorAll('customHeaders > add')].find(
      (add) => add.closest('location') === null && add.getAttribute('name') === name,
    )?.getAttribute('value');

  it('accepts only GET and HEAD and sends no Server or X-Powered-By header', () => {
    const filtering = document.querySelector('security > requestFiltering');
    expect(filtering?.getAttribute('removeServerHeader')).toBe('true');
    expect(filtering?.querySelector('verbs')?.getAttribute('allowUnlisted')).toBe('false');
    const verbs = [...(filtering?.querySelectorAll('verbs > add') ?? [])].map((add) => [add.getAttribute('verb'), add.getAttribute('allowed')]);
    expect(verbs).toEqual([
      ['GET', 'true'],
      ['HEAD', 'true'],
    ]);
    expect(document.querySelector('customHeaders > remove[name="X-Powered-By"]')).not.toBeNull();
  });

  it('sends a Content-Security-Policy that allows only local code and the API origin', () => {
    const policy = Object.fromEntries(
      (siteHeader('Content-Security-Policy') ?? '')
        .split(';')
        .map((directive) => directive.trim().split(/\s+/))
        .map(([name = '', ...values]) => [name, values]),
    );

    expect(policy['default-src']).toEqual(["'self'"]);
    expect(policy['script-src']).toEqual(["'self'"]);
    expect(policy['object-src']).toEqual(["'none'"]);
    expect(policy['frame-ancestors']).toEqual(["'none'"]);
    expect(policy['base-uri']).toEqual(["'self'"]);
    // config.json from this site plus exactly one HTTPS API origin (no wildcard, no path).
    expect(policy['connect-src']).toHaveLength(2);
    expect(policy['connect-src']?.[0]).toBe("'self'");
    expect(policy['connect-src']?.[1]).toMatch(/^https:\/\/[a-z0-9.-]+(:\d+)?$/);
    expect(Object.values(policy).flat().join(' ')).not.toMatch(/unsafe-eval|\*/);
  });

  it('sends nosniff, no framing, no referrer and a modest HSTS', () => {
    expect(siteHeader('X-Content-Type-Options')).toBe('nosniff');
    expect(siteHeader('X-Frame-Options')).toBe('DENY');
    expect(siteHeader('Referrer-Policy')).toBe('no-referrer');
    expect(siteHeader('Strict-Transport-Security')).toBe('max-age=2592000');
  });
});
