import { BookOpen, CircleQuestionMark, FileLock, Headset, ShieldCheck, TicketCheck, User } from '@lucide/svelte';
import type { HandoffReason, Role, SourceType } from './types';

type Icon = typeof User;

export interface RoleMeta {
  id: Role;
  label: string;
  short: string;
  description: string;
  icon: Icon;
}

export const ROLES: RoleMeta[] = [
  { id: 'public', label: 'Customer (Public)', short: 'Customer', description: 'Manuals, FAQs & resolved tickets', icon: User },
  { id: 'support_agent', label: 'Support Agent', short: 'Agent', description: '+ internal escalation playbook', icon: Headset },
  { id: 'hr_admin', label: 'HR / Admin', short: 'HR / Admin', description: '+ confidential HR policies', icon: ShieldCheck },
];

export const ROLE_SCOPE: Record<Role, Role[]> = {
  public: ['public'],
  support_agent: ['public', 'support_agent'],
  hr_admin: ['public', 'support_agent', 'hr_admin'],
};

export const roleLabel = (role: Role) => ROLES.find((r) => r.id === role)?.label ?? role;
export const tierLabel = (role: Role) => (role === 'public' ? 'Public' : role === 'support_agent' ? 'Support Agent' : 'HR / Admin');

export interface SourceMeta {
  label: string;
  plural: string;
  icon: Icon;
  /** Badge pill classes. Full literal strings so Tailwind can detect them. */
  badge: string;
  /** Inline citation chip classes. */
  chip: string;
  accent: string;
}

export const SOURCE_META: Record<SourceType, SourceMeta> = {
  manual: {
    label: 'Manual', plural: 'Product Manuals', icon: BookOpen,
    badge: 'bg-sky-50 text-sky-700 ring-sky-600/20',
    chip: 'bg-sky-100 text-sky-800 hover:bg-sky-200 ring-sky-300',
    accent: 'border-l-sky-500',
  },
  faq: {
    label: 'FAQ', plural: 'FAQs', icon: CircleQuestionMark,
    badge: 'bg-violet-50 text-violet-700 ring-violet-600/20',
    chip: 'bg-violet-100 text-violet-800 hover:bg-violet-200 ring-violet-300',
    accent: 'border-l-violet-500',
  },
  resolved_ticket: {
    label: 'Resolved Ticket', plural: 'Resolved Tickets', icon: TicketCheck,
    badge: 'bg-emerald-50 text-emerald-700 ring-emerald-600/25',
    chip: 'bg-emerald-100 text-emerald-800 hover:bg-emerald-200 ring-emerald-300',
    accent: 'border-l-emerald-500',
  },
  internal_policy: {
    label: 'Internal Policy', plural: 'Internal Policies', icon: FileLock,
    badge: 'bg-amber-50 text-amber-800 ring-amber-600/25',
    chip: 'bg-amber-100 text-amber-900 hover:bg-amber-200 ring-amber-300',
    accent: 'border-l-amber-500',
  },
};

export const SOURCE_ORDER: SourceType[] = ['manual', 'faq', 'resolved_ticket', 'internal_policy'];

export const badgeLabel = (sourceType: SourceType, pageOrTicketId: string) =>
  sourceType === 'resolved_ticket' ? `Resolved Ticket #${pageOrTicketId}` : SOURCE_META[sourceType].label;

/** Older documents are located by page number; web articles and sample documents by section heading. */
export const isPageNumber = (pageOrTicketId: string) => /^\d+$/.test(pageOrTicketId);

export const locatorLabel = (sourceType: SourceType, pageOrTicketId: string) =>
  sourceType === 'resolved_ticket'
    ? `Ticket #${pageOrTicketId}`
    : isPageNumber(pageOrTicketId)
      ? `Page ${pageOrTicketId}`
      : `Section: ${pageOrTicketId}`;

/** Compact form for citation chips: "p. 3" or the section heading. */
export const shortLocator = (pageOrTicketId: string) =>
  isPageNumber(pageOrTicketId) ? `p. ${pageOrTicketId}` : pageOrTicketId;

export const HANDOFF_COPY: Record<HandoffReason, { title: string; body: string }> = {
  no_relevant_sources: {
    title: 'No verified source for this question',
    body: 'Nothing in the knowledge base available to your role matched this question closely enough, so no answer was written.',
  },
  model_declined: {
    title: 'The sources did not answer this',
    body: 'Related passages were found, but they do not contain the answer, so the assistant did not guess.',
  },
  partial_answer: {
    title: 'Only partly covered',
    body: 'Part of this question is not covered by the knowledge base. A human agent can follow up on the rest.',
  },
  uncited_answer: {
    title: 'Answer could not be verified',
    body: 'The reply did not cite any source, so it is treated as unverified.',
  },
};
