/**
 * The five non-linear Stages of a Session (see GLOSSARY.md). Order is the suggested
 * workflow order only; users may enter any Stage at any time.
 */
export const STAGES = [
  {
    id: 'grill-and-adr',
    label: 'Grill & ADR',
    summary: 'Stress-test the idea with the agent and capture decisions as ADRs and glossary terms.',
  },
  {
    id: 'spec-and-tickets',
    label: 'Spec & Tickets',
    summary: 'Synthesize a spec and decompose it into vertical tracer-bullet tickets.',
  },
  {
    id: 'live-work',
    label: 'Live Work',
    summary: 'Explore ticket dependencies, acceptance criteria, and local worktrees.',
  },
  {
    id: 'code-analysis',
    label: 'Code Analysis',
    summary: 'Inspect diagnostics, architecture boundaries, and call graphs from the Code Analyzer.',
  },
  {
    id: 'final-review',
    label: 'Final Review',
    summary: 'Check traceability, review findings, and open the pull request.',
  },
] as const;

export type Stage = (typeof STAGES)[number];
export type StageId = Stage['id'];
