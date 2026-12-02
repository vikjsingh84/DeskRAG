import { api, ApiError, setAccessToken, setSessionExpiredHandler } from '../api';
import { roleLabel } from '../labels';
import type {
  AppConfig,
  ApiProblem, AuthConfig, ChatAnswer, Citation, DocumentItem, DocumentList, Role, Session, StreamMeta,
} from '../types';

export interface EscalationState {
  status: 'idle' | 'submitting' | 'created' | 'failed';
  ticketId?: string;
  error?: string;
}

export type ChatMessage =
  | { id: string; kind: 'user'; text: string }
  | { id: string; kind: 'streaming'; question: string; text: string; meta: StreamMeta | null }
  | { id: string; kind: 'assistant'; question: string; answer: ChatAnswer; escalation: EscalationState }
  | { id: string; kind: 'error'; question: string; problem: ApiProblem }
  | { id: string; kind: 'notice'; text: string };

export interface Toast {
  id: number;
  tone: 'success' | 'error' | 'info';
  title: string;
  body?: string;
}

export const storage = {
  get(key: string): string | null {
    try {
      return localStorage.getItem(`deskrag.${key}`);
    } catch {
      return null;
    }
  },
  set(key: string, value: string | null) {
    try {
      if (value === null) localStorage.removeItem(`deskrag.${key}`);
      else localStorage.setItem(`deskrag.${key}`, value);
    } catch {
      /* storage unavailable (private mode): preferences just won't persist */
    }
  },
};

const newId = () => Math.random().toString(36).slice(2, 10);

export const asProblem = (e: unknown): ApiProblem =>
  e instanceof ApiError ? e.problem : { title: 'Unexpected error', detail: e instanceof Error ? e.message : String(e) };

const isAbort = (e: unknown) => e instanceof DOMException && e.name === 'AbortError';

/** Restores a saved session if it has not expired. The server still validates the token on every call. */
export function loadSession(raw: string | null, now = Date.now()): Session | null {
  if (!raw) return null;
  try {
    const s = JSON.parse(raw) as Session;
    if (!s?.accessToken || !s.user?.role) return null;
    // Treat tokens within a minute of expiry as expired so a request never races the deadline.
    if (Date.parse(s.expiresAt) - 60_000 <= now) return null;
    return s;
  } catch {
    return null;
  }
}

/** Global app state shared by every component (Svelte 5 runes in a .svelte.ts module). */
class AppState {
  session = $state<Session | null>(null);
  authConfig = $state<AuthConfig | null>(null);
  /** Product name and starter questions; null until loaded (or if the server is older). */
  config = $state<AppConfig | null>(null);
  productName = $derived(this.config?.productName ?? 'AeroHub Pro X1');
  signingIn = $state(false);
  role = $derived<Role>(this.session?.user.role ?? 'public');
  isStaff = $derived(this.session?.user.isStaff ?? false);

  documents = $state<DocumentList | null>(null);
  documentsError = $state<ApiProblem | null>(null);

  messages = $state<ChatMessage[]>([]);
  pending = $state(false);
  /** Server-side conversation the next question continues; null starts a new one. */
  conversationId = $state<string | null>(null);
  #abort: AbortController | null = null;

  /** The assistant message shown in the Source Inspector, and the citation selected inside it. */
  inspectedMessageId = $state<string | null>(null);
  selectedCitation = $state<number | null>(null);
  inspectorOpen = $state(true);
  sidebarOpen = $state(false);

  toasts = $state<Toast[]>([]);
  #toastSeq = 0;

  inspectedMessage = $derived.by(() => {
    const assistant = this.messages.filter((m) => m.kind === 'assistant');
    return assistant.find((m) => m.id === this.inspectedMessageId) ?? assistant.at(-1) ?? null;
  });

  selected = $derived.by((): Citation | null => {
    const m = this.inspectedMessage;
    if (!m || this.selectedCitation === null) return null;
    return m.answer.citations.find((c) => c.number === this.selectedCitation) ?? null;
  });

  constructor() {
    const saved = loadSession(storage.get('session'));
    if (saved) {
      this.session = saved;
      setAccessToken(saved.accessToken);
    } else {
      storage.set('session', null);
    }
    setSessionExpiredHandler(() => this.#expire());
  }

  async init() {
    const config = api.authConfig().then(
      (c) => (this.authConfig = c),
      () => (this.authConfig = null),
    );
    const settings = api.config().then(
      (c) => (this.config = c),
      () => (this.config = null),
    );
    await Promise.all([config, settings, this.refreshDocuments()]);
  }

  async refreshDocuments() {
    try {
      this.documents = await api.documents();
      this.documentsError = null;
    } catch (e) {
      this.documentsError = asProblem(e);
    }
  }

  // ---- Identity -------------------------------------------------------------------------------------------

  #applySession(session: Session | null, notice: string) {
    const previous = this.role;
    this.stop();
    this.session = session;
    setAccessToken(session?.accessToken ?? null);
    storage.set('session', session ? JSON.stringify(session) : null);
    this.selectedCitation = null;
    // History is bound to the identity on the server, so a new identity starts a new conversation.
    this.conversationId = null;
    if (previous !== this.role || session) this.messages.push({ id: newId(), kind: 'notice', text: notice });
    void this.refreshDocuments();
  }

  #expire() {
    if (!this.session) return;
    this.#applySession(null, 'Your session expired. You are now browsing as a Customer.');
    this.toast('info', 'Signed out', 'Your session expired. Sign in again to continue as staff.');
  }

  /** Role switcher: Customer signs out; staff roles use the one-click demo sign-in when the server allows it. */
  async setRole(role: Role) {
    if (role === this.role || this.signingIn) return;
    if (role === 'public') {
      this.signOut();
      return;
    }
    this.signingIn = true;
    try {
      const session = await api.demoSignIn(role);
      this.#applySession(session, `Signed in as ${session.user.displayName}. Search is now scoped to ${roleLabel(role)}.`);
    } catch (e) {
      const p = asProblem(e);
      this.toast('error', 'Could not switch role', p.detail ?? p.title);
    } finally {
      this.signingIn = false;
    }
  }

  async signIn(username: string, password: string): Promise<string | null> {
    if (this.signingIn) return null;
    this.signingIn = true;
    try {
      const session = await api.signIn(username.trim(), password);
      this.#applySession(session, `Signed in as ${session.user.displayName} (${session.user.roleLabel}).`);
      return null;
    } catch (e) {
      const p = asProblem(e);
      return p.detail ?? p.title;
    } finally {
      this.signingIn = false;
    }
  }

  signOut() {
    if (!this.session) return;
    this.#applySession(null, 'Signed out. Search is now scoped to Customer.');
  }

  // ---- Chat -----------------------------------------------------------------------------------------------

  #replace(id: string, message: ChatMessage) {
    const index = this.messages.findIndex((m) => m.id === id);
    if (index >= 0) this.messages[index] = message;
    else this.messages.push(message);
  }

  async ask(question: string) {
    const text = question.trim();
    if (!text || this.pending) return;

    this.messages.push({ id: newId(), kind: 'user', text });
    const id = newId();
    this.messages.push({ id, kind: 'streaming', question: text, text: '', meta: null });
    this.pending = true;
    const abort = new AbortController();
    this.#abort = abort;

    try {
      let finished = false;
      for await (const event of api.chatStream({ question: text, conversationId: this.conversationId }, abort.signal)) {
        const live = this.messages.find((m) => m.id === id);
        if (event.type === 'meta') {
          this.conversationId = event.meta.conversationId;
          if (live?.kind === 'streaming') live.meta = event.meta;
        } else if (event.type === 'delta') {
          if (live?.kind === 'streaming') live.text = event.reset ? event.text : live.text + event.text;
        } else if (event.type === 'done') {
          finished = true;
          this.conversationId = event.answer.conversationId;
          this.#replace(id, { id, kind: 'assistant', question: text, answer: event.answer, escalation: { status: 'idle' } });
          this.inspectedMessageId = id;
          this.selectedCitation = event.answer.citations.find((c) => c.cited)?.number ?? null;
        } else if (event.type === 'error') {
          finished = true;
          this.#replace(id, { id, kind: 'error', question: text, problem: event.error });
        }
      }
      if (!finished) {
        this.#replace(id, {
          id, kind: 'error', question: text,
          problem: { title: 'The answer was cut off', detail: 'The connection closed before the answer was complete.', code: 'stream_incomplete' },
        });
      }
    } catch (e) {
      if (isAbort(e)) {
        this.#replace(id, { id, kind: 'notice', text: 'Stopped. Partial answers are discarded because they have not been checked against their sources.' });
      } else {
        this.#replace(id, { id, kind: 'error', question: text, problem: asProblem(e) });
      }
    } finally {
      if (this.#abort === abort) this.#abort = null;
      this.pending = false;
    }
  }

  stop() {
    this.#abort?.abort();
  }

  retry(messageId: string) {
    const m = this.messages.find((x) => x.id === messageId);
    if (!m || m.kind !== 'error' || this.pending) return;
    this.messages = this.messages.filter((x) => x.id !== messageId);
    // Drop the user bubble that produced the error; ask() re-adds it.
    const lastUser = this.messages.findLastIndex((x) => x.kind === 'user' && x.text === m.question);
    if (lastUser >= 0) this.messages.splice(lastUser, 1);
    void this.ask(m.question);
  }

  selectCitation(messageId: string, number: number) {
    this.inspectedMessageId = messageId;
    this.selectedCitation = number;
    this.inspectorOpen = true;
  }

  async escalate(messageId: string, contactEmail: string) {
    const m = this.messages.find((x) => x.id === messageId);
    if (!m || m.kind !== 'assistant' || m.escalation.status === 'submitting') return;
    m.escalation = { status: 'submitting' };
    try {
      const created = await api.escalate({
        question: m.question,
        reason: m.answer.handoffReason,
        contactEmail: contactEmail.trim() || undefined,
      });
      m.escalation = { status: 'created', ticketId: created.ticketId };
      this.toast('success', `Support ticket ${created.ticketId} created`, 'A human agent will follow up. The question and your role were attached.');
    } catch (e) {
      const problem = asProblem(e);
      m.escalation = { status: 'failed', error: problem.detail ?? problem.title };
      this.toast('error', 'Could not create the ticket', problem.detail ?? problem.title);
    }
  }

  clearChat() {
    this.stop();
    this.messages = [];
    this.conversationId = null;
    this.inspectedMessageId = null;
    this.selectedCitation = null;
  }

  // ---- Knowledge base review ------------------------------------------------------------------------------

  async reviewDocument(doc: DocumentItem, action: 'approve' | 'reject' | 'delete') {
    const title = doc.title ?? 'Document';
    try {
      if (action === 'approve') await api.approveDocument(doc.id);
      else if (action === 'reject') await api.rejectDocument(doc.id);
      else await api.deleteDocument(doc.id);
      const done = { approve: 'Published', reject: 'Rejected', delete: 'Removed' }[action];
      this.toast(action === 'approve' ? 'success' : 'info', `${done}: ${title}`,
        action === 'approve' ? 'It is now searchable for everyone in its tier.' : undefined);
    } catch (e) {
      const p = asProblem(e);
      this.toast('error', `Could not ${action} "${title}"`, p.detail ?? p.title);
    }
    await this.refreshDocuments();
  }

  toast(tone: Toast['tone'], title: string, body?: string) {
    const id = ++this.#toastSeq;
    this.toasts.push({ id, tone, title, body });
    setTimeout(() => this.dismissToast(id), tone === 'error' ? 8000 : 5000);
  }

  dismissToast(id: number) {
    this.toasts = this.toasts.filter((t) => t.id !== id);
  }
}

export const app = new AppState();
