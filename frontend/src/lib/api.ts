import type {
  AppConfig,
  ApiProblem, AuditEntry, AuthConfig, ChatAnswer, ChatStreamEvent, ChunkContext, DocumentList, Escalation, Health, Me,
  Role, Session, SourceType, UrlImportResult,
} from './types';

export class ApiError extends Error {
  constructor(public readonly problem: ApiProblem, public readonly status: number) {
    super(problem.detail ?? problem.title);
  }
}

const apiUnreachable: ApiProblem = {
  code: 'api_unreachable',
  title: 'Cannot reach the DeskRAG API',
  detail: 'The backend is not responding on /api.',
  hint: 'Start it with: dotnet run --project backend/DeskRAG.Api (it listens on http://localhost:5080).',
};

/** Bearer token for the signed-in user; null means an anonymous customer. */
let accessToken: string | null = null;
let onSessionExpired: (() => void) | null = null;

export function setAccessToken(token: string | null) {
  accessToken = token;
}

export function setSessionExpiredHandler(handler: () => void) {
  onSessionExpired = handler;
}

function buildHeaders(init: RequestInit): Headers {
  const headers = new Headers(init.headers);
  if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`);
  if (init.body && !(init.body instanceof FormData)) headers.set('Content-Type', 'application/json');
  return headers;
}

/** Turns a failed response into an ApiError carrying the server's problem details. */
export async function toApiError(response: Response): Promise<ApiError> {
  const isJson = response.headers.get('content-type')?.includes('json') ?? false;
  // A dev proxy answers 500/502/504 with a non-JSON body when the backend is down.
  if (!isJson && response.status >= 500) return new ApiError({ ...apiUnreachable, status: response.status }, response.status);
  let problem: ApiProblem;
  try {
    problem = isJson ? await response.json() : { title: response.statusText || `HTTP ${response.status}` };
  } catch {
    problem = { title: response.statusText || `HTTP ${response.status}` };
  }
  if (problem.errors && !problem.detail) problem.detail = Object.values(problem.errors).flat().join(' ');
  if (response.status === 429 && !problem.detail) problem.detail = 'Too many requests. Wait a moment and try again.';
  return new ApiError({ ...problem, status: response.status }, response.status);
}

async function send(path: string, init: RequestInit = {}): Promise<Response> {
  let response: Response;
  try {
    response = await fetch(`/api${path}`, { ...init, headers: buildHeaders(init) });
  } catch (e) {
    if (e instanceof DOMException && e.name === 'AbortError') throw e;
    throw new ApiError(apiUnreachable, 0);
  }
  if (!response.ok) {
    const error = await toApiError(response);
    if (response.status === 401 && accessToken) onSessionExpired?.();
    throw error;
  }
  return response;
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const response = await send(path, init);
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

/**
 * Reads newline-delimited JSON events from a streaming response body.
 * Handles events split across network chunks and a final line without a trailing newline.
 */
export async function* readNdjson<T>(body: ReadableStream<Uint8Array>): AsyncGenerator<T> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  try {
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      let newline: number;
      while ((newline = buffer.indexOf('\n')) >= 0) {
        const line = buffer.slice(0, newline).trim();
        buffer = buffer.slice(newline + 1);
        if (line) yield JSON.parse(line) as T;
      }
    }
    const rest = (buffer + decoder.decode()).trim();
    if (rest) yield JSON.parse(rest) as T;
  } finally {
    reader.releaseLock();
  }
}

export interface ChatRequestBody {
  question: string;
  conversationId: string | null;
}

export const api = {
  config: () => request<AppConfig>('/config'),
  authConfig: () => request<AuthConfig>('/auth/config'),
  me: () => request<Me>('/auth/me'),
  demoSignIn: (role: Role) => request<Session>('/auth/demo', { method: 'POST', body: JSON.stringify({ role }) }),
  signIn: (username: string, password: string) =>
    request<Session>('/auth/login', { method: 'POST', body: JSON.stringify({ username, password }) }),

  chat: (body: ChatRequestBody) => request<ChatAnswer>('/chat', { method: 'POST', body: JSON.stringify(body) }),

  /** Streams an answer. Errors before the first event throw ApiError; later failures arrive as an `error` event. */
  async *chatStream(body: ChatRequestBody, signal: AbortSignal): AsyncGenerator<ChatStreamEvent> {
    const response = await send('/chat/stream', { method: 'POST', body: JSON.stringify(body), signal });
    if (!response.body) throw new ApiError({ title: 'Streaming is not supported by this browser' }, 0);
    yield* readNdjson<ChatStreamEvent>(response.body);
  },

  documents: () => request<DocumentList>('/documents'),

  importUrl: (url: string, accessRole: Role, sourceType: SourceType) =>
    request<UrlImportResult>('/documents/import-url', { method: 'POST', body: JSON.stringify({ url, accessRole, sourceType }) }),

  approveDocument: (id: number) => request<unknown>(`/documents/${id}/approve`, { method: 'POST' }),
  rejectDocument: (id: number) => request<void>(`/documents/${id}/reject`, { method: 'POST' }),
  deleteDocument: (id: number) => request<void>(`/documents/${id}`, { method: 'DELETE' }),

  chunkContext: (chunkId: number) => request<ChunkContext>(`/documents/chunks/${chunkId}/context`),

  escalate: (body: { question: string; reason: string | null; contactEmail?: string; notes?: string }) =>
    request<Escalation>('/escalations', { method: 'POST', body: JSON.stringify(body) }),

  audit: () => request<AuditEntry[]>('/audit'),

  health: () => request<Health>('/health'),
};
