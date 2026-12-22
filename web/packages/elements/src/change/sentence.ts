// The status as one sentence (spec §4, staff chat): instead of the "waiting" pill, a compact card in the chat says where
// the change stands, built on the client from fields the card already has (status, approvals, can.*, decisions) - no
// contract change. Approvers are never named ahead: who may approve is decided per id and cannot be listed.
import type { Change } from '@vetoable/client';
import type { MessageKey, Params } from '../messages.js';
import { shownStatus } from './parts.js';

export type SentenceTone = 'wait' | 'ok' | 'no' | 'warn';

export function statusSentence(t: (key: MessageKey, params?: Params) => string, c: Change): { text: string; tone: SentenceTone } {
  const s = shownStatus(c);
  const last = (d: 'approve' | 'reject') => [...c.decisions].reverse().find((x) => x.decision === d) ?? null;
  const more = Math.max(1, c.requiredApprovals - c.approvals);
  switch (s) {
    case 'out-of-date':
    case 'stale':
      return { text: t('sentence.out-of-date'), tone: 'warn' };
    case 'waiting':
      if (c.can.approve) return { text: t('sentence.yours'), tone: 'wait' };
      if (c.can.withdraw) return { text: t(more === 1 ? 'sentence.mine.one' : 'sentence.mine.many', { n: more }), tone: 'wait' };
      return { text: t(more === 1 ? 'sentence.waiting.one' : 'sentence.waiting.many', { n: more }), tone: 'wait' };
    case 'approved': {
      const by = last('approve');
      return { text: by ? t('sentence.approved.by', { by: by.by }) : t('sentence.approved'), tone: 'ok' };
    }
    case 'applied': {
      const by = last('approve');
      return { text: by ? t('sentence.applied.by', { by: by.by }) : t('sentence.applied'), tone: 'ok' };
    }
    case 'rejected': {
      const by = last('reject');
      if (!by) return { text: t('sentence.rejected'), tone: 'no' };
      return { text: by.reason ? t('sentence.rejected.why', { by: by.by, reason: by.reason }) : t('sentence.rejected.by', { by: by.by }), tone: 'no' };
    }
    case 'withdrawn':
      return { text: t('sentence.withdrawn'), tone: 'no' };
    case 'expired':
      return { text: t('sentence.expired'), tone: 'no' };
    case 'failed':
      return { text: t('sentence.failed'), tone: 'no' };
    case 'taken-back':
      return { text: t('sentence.taken-back'), tone: 'no' };
    default:
      return { text: t(`status.${s}` as MessageKey), tone: 'wait' };
  }
}
