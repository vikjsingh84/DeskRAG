import { describe, expect, it } from 'vitest';
import { readNdjson, toApiError } from './api';

function streamOf(...chunks: (string | Uint8Array)[]): ReadableStream<Uint8Array> {
  const encoder = new TextEncoder();
  return new ReadableStream({
    start(controller) {
      for (const c of chunks) controller.enqueue(typeof c === 'string' ? encoder.encode(c) : c);
      controller.close();
    },
  });
}

async function collect<T>(gen: AsyncGenerator<T>): Promise<T[]> {
  const out: T[] = [];
  for await (const item of gen) out.push(item);
  return out;
}

describe('readNdjson', () => {
  it('parses events split across chunks', async () => {
    const events = await collect(readNdjson(streamOf('{"type":"me', 'ta"}\n{"type":"delta","text":"Hi"}\n')));
    expect(events).toEqual([{ type: 'meta' }, { type: 'delta', text: 'Hi' }]);
  });

  it('parses a final line without a trailing newline and skips blank lines', async () => {
    const events = await collect(readNdjson(streamOf('{"a":1}\n\n', '{"a":2}')));
    expect(events).toEqual([{ a: 1 }, { a: 2 }]);
  });

  it('keeps multi-byte characters intact when split between chunks', async () => {
    const bytes = new TextEncoder().encode('{"text":"Café ✓"}\n');
    const cut = bytes.indexOf(0xc3) + 1; // split inside "é"
    const events = await collect(readNdjson(streamOf(bytes.slice(0, cut), bytes.slice(cut))));
    expect(events).toEqual([{ text: 'Café ✓' }]);
  });
});

describe('toApiError', () => {
  it('reports an unreachable backend when the proxy answers with a non-JSON 502', async () => {
    const error = await toApiError(new Response('Bad Gateway', { status: 502 }));
    expect(error.problem.code).toBe('api_unreachable');
  });

  it('keeps server problem details, including the trace id', async () => {
    const body = { title: 'Forbidden', detail: 'Staff only', code: 'forbidden', traceId: '00-abc' };
    const error = await toApiError(Response.json(body, { status: 403 }));
    expect(error.status).toBe(403);
    expect(error.problem).toMatchObject({ detail: 'Staff only', traceId: '00-abc', status: 403 });
  });

  it('flattens validation errors into the detail', async () => {
    const error = await toApiError(Response.json({ title: 'Invalid', errors: { question: ['Question is required.'] } }, { status: 400 }));
    expect(error.message).toBe('Question is required.');
  });

  it('explains rate limiting when the server gives no detail', async () => {
    const error = await toApiError(Response.json({ title: 'Too Many Requests' }, { status: 429 }));
    expect(error.problem.detail).toMatch(/wait a moment/i);
  });
});
