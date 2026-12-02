import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { app, loadSession } from './app.svelte';
import { setAccessToken } from '../api';

const answer = {
  id: 'a1',
  conversationId: 'conv-1',
  answer: 'Hold the reset button for 15 seconds [1].',
  citations: [{ number: 1, cited: true }],
  requiresHandoff: false,
  handoffReason: null,
};

function ndjson(events: unknown[]): Response {
  const body = events.map((e) => JSON.stringify(e)).join('\n') + '\n';
  return new Response(body, { status: 200, headers: { 'content-type': 'application/x-ndjson' } });
}

describe('loadSession', () => {
  const session = (expiresAt: string) => JSON.stringify({ accessToken: 't', expiresAt, user: { role: 'support_agent' } });
  const now = Date.parse('2026-01-01T00:00:00Z');

  it('restores a session that is still valid', () => {
    expect(loadSession(session('2026-01-01T01:00:00Z'), now)?.accessToken).toBe('t');
  });

  it('drops sessions that are expired or about to expire', () => {
    expect(loadSession(session('2026-01-01T00:00:30Z'), now)).toBeNull();
  });

  it('ignores malformed data', () => {
    expect(loadSession('{not json', now)).toBeNull();
    expect(loadSession(JSON.stringify({ accessToken: 't' }), now)).toBeNull();
    expect(loadSession(null, now)).toBeNull();
  });
});

describe('AppState chat', () => {
  beforeEach(() => {
    app.clearChat();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('streams an answer and keeps the server conversation id', async () => {
    const fetchMock = vi.fn(async () =>
      ndjson([
        { type: 'meta', meta: { conversationId: 'conv-1', sources: [{ number: 1 }] } },
        { type: 'delta', text: 'Hold the reset ' },
        { type: 'delta', text: 'button…' },
        { type: 'done', answer },
      ]),
    );
    vi.stubGlobal('fetch', fetchMock);

    await app.ask('How do I reset?');

    expect(app.pending).toBe(false);
    expect(app.conversationId).toBe('conv-1');
    const last = app.messages.at(-1);
    expect(last?.kind).toBe('assistant');
    expect(app.selectedCitation).toBe(1);

    // The next question continues the same server-side conversation.
    fetchMock.mockResolvedValueOnce(ndjson([{ type: 'done', answer }]));
    await app.ask('How long does it take?');
    const body = JSON.parse((fetchMock.mock.calls[1] as unknown as [string, RequestInit])[1].body as string);
    expect(body.conversationId).toBe('conv-1');
  });

  it('shows an error when the stream ends without a final answer', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => ndjson([{ type: 'delta', text: 'Partial' }])));
    await app.ask('How do I reset?');
    const last = app.messages.at(-1);
    expect(last?.kind).toBe('error');
    expect(last?.kind === 'error' && last.problem.code).toBe('stream_incomplete');
  });

  it('replaces a stopped answer with a notice', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(
        (_url: string, init: RequestInit) =>
          new Promise<Response>((_resolve, reject) =>
            init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError'))),
          ),
      ),
    );
    const pending = app.ask('How do I reset?');
    expect(app.pending).toBe(true);
    app.stop();
    await pending;

    expect(app.pending).toBe(false);
    expect(app.messages.at(-1)?.kind).toBe('notice');
  });

  it('signs out when the server rejects an expired session', async () => {
    app.session = { accessToken: 'old', expiresAt: '2999-01-01T00:00:00Z', user: { subject: 's', displayName: 'Agent', role: 'support_agent', roleLabel: 'Support agent', isAuthenticated: true, isStaff: true } };
    setAccessToken('old');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => Response.json({ title: 'Session expired', code: 'session_expired' }, { status: 401 })),
    );

    await app.ask('Show me the internal policy');

    expect(app.session).toBeNull();
    expect(app.role).toBe('public');
    expect(app.messages.map((m) => m.kind)).toEqual(['user', 'error', 'notice']);
  });
});
