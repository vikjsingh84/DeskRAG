import type { Role, StarterQuestion } from './types';

export interface StarterPrompt {
  text: string;
  tag: string;
  tone: 'ticket' | 'rbac' | 'handoff' | 'docs';
}

const ticket: StarterPrompt = {
  text: 'My factory reset button stopped working after updating to firmware v3.4. How do I reset the router?',
  tag: 'Learns from Resolved Ticket #TK-4092',
  tone: 'ticket',
};
const hrPolicy: StarterPrompt = {
  text: 'What is the employee discount on AeroHub hardware, and who is eligible?',
  tag: 'RBAC test · HR-only policy',
  tone: 'rbac',
};
const outOfScope: StarterPrompt = {
  text: 'Can you recommend a good vegetarian lasagna recipe?',
  tag: 'Out of scope → human handoff',
  tone: 'handoff',
};

export const STARTER_PROMPTS: Record<Role, StarterPrompt[]> = {
  public: [
    ticket,
    { text: 'What does a pulsing amber LED mean on the X1?', tag: 'Product manual', tone: 'docs' },
    hrPolicy,
    outOfScope,
  ],
  support_agent: [
    ticket,
    { text: 'When can I approve an RMA without a support bundle?', tag: 'Agent-only playbook', tone: 'rbac' },
    { text: 'The app shows error E-217. What fixed it for other customers?', tag: 'Exact error-code match', tone: 'ticket' },
    hrPolicy,
    outOfScope,
  ],
  hr_admin: [
    hrPolicy,
    { text: 'How often are company laptops refreshed, and who approves early replacements?', tag: 'HR policy', tone: 'rbac' },
    ticket,
    outOfScope,
  ],
};

/**
 * Starter questions for the empty chat. A deployment that configures its own (GET /api/config) gets those, plus the
 * out-of-scope sample that demonstrates the human handoff; otherwise the built-in samples for the bundled data are used.
 */
export function startersFor(role: Role, configured: readonly StarterQuestion[] | undefined): StarterPrompt[] {
  if (!configured?.length) return STARTER_PROMPTS[role];
  return [...configured.slice(0, 5).map((q) => ({ text: q.text, tag: q.tag, tone: 'docs' as const })), outOfScope];
}
