export type Role = 'public' | 'support_agent' | 'hr_admin';
export type SourceType = 'manual' | 'faq' | 'resolved_ticket' | 'internal_policy';
export type HandoffReason = 'no_relevant_sources' | 'model_declined' | 'partial_answer' | 'uncited_answer';

export interface Citation {
  number: number;
  chunkId: number;
  documentId: number;
  docTitle: string;
  sourceType: SourceType;
  pageOrTicketId: string;
  accessRole: Role;
  cited: boolean;
  text: string;
  /** Original web page for imported articles. */
  sourceUrl?: string | null;
}

export interface ChatAnswer {
  id: string;
  conversationId: string;
  answer: string;
  requiresHandoff: boolean;
  handoffReason: HandoffReason | null;
  role: Role;
  citations: Citation[];
  nearMisses: Citation[];
}

export interface DocumentItem {
  id: number;
  title: string | null;
  sourceType: SourceType;
  accessRole: Role;
  origin: 'seed' | 'upload';
  pageCount: number;
  chunkCount: number;
  pendingEmbeddings: number;
  locked: boolean;
  createdAt: string;
  status: DocumentStatus;
  canReview: boolean;
  canDelete: boolean;
  sourceUrl?: string | null;
}

export interface StarterQuestion {
  text: string;
  tag: string;
}

/** Deployment settings from GET /api/config. */
export interface AppConfig {
  productName: string;
  starterQuestions: StarterQuestion[];
}

export interface DocumentList {
  role: Role;
  roleLabel: string;
  roleScope: Role[];
  accessibleCount: number;
  totalCount: number;
  awaitingReview: number;
  documents: DocumentItem[];
}

export interface UrlImportResult {
  documentId: number;
  title: string;
  sourceUrl: string;
  sourceType: SourceType;
  accessRole: Role;
  pageCount: number;
  chunkCount: number;
  outcome: 'created' | 'updated' | 'unchanged';
  status: DocumentStatus;
  /** Set when the page was saved but is not searchable yet. */
  note: string | null;
}

export interface ChunkContext {
  chunkId: number;
  documentId: number;
  docTitle: string;
  sourceType: SourceType;
  pageOrTicketId: string;
  accessRole: Role;
  rawText: string;
  charStart: number;
  charEnd: number;
  pageText: string;
  sourceUrl?: string | null;
}

export interface Escalation {
  id: number;
  ticketId: string;
  question: string;
  role: Role;
  reason: string | null;
  contactEmail: string | null;
  notes: string | null;
  status: string;
  createdAt: string;
}

export interface Health {
  status: string;
}

/** RFC 7807 problem details, plus DeskRAG's extensions. */
export interface ApiProblem {
  title: string;
  detail?: string;
  hint?: string;
  code?: string;
  status?: number;
  errors?: Record<string, string[]>;
  traceId?: string;
}

export type DocumentStatus = 'approved' | 'pending';

export interface Me {
  subject: string;
  displayName: string;
  role: Role;
  roleLabel: string;
  isAuthenticated: boolean;
  isStaff: boolean;
}

export interface Session {
  accessToken: string;
  expiresAt: string;
  user: Me;
}

export interface AuthConfig {
  provider: 'local' | 'external';
  passwordLogin: boolean;
  demoLogin: boolean;
  demoAccounts: { role: Role; roleLabel: string; displayName: string }[];
}

export interface StreamMeta {
  conversationId: string;
  sources: Citation[];
}

export type ChatStreamEvent =
  | { type: 'meta'; meta: StreamMeta }
  | { type: 'delta'; text: string; reset?: boolean | null }
  | { type: 'done'; answer: ChatAnswer }
  | { type: 'error'; error: ApiProblem };

export interface AuditEntry {
  id: number;
  at: string;
  actor: string;
  actorRole: string;
  action: string;
  target: string | null;
  detail: string | null;
}
