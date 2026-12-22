// @vetoable/elements: one <script type="module"> registers every window. Configuration, if any, is one call or one tag:
//   Vetoable.configure({ baseUrl: '/vetoable', auth: 'cookie' })   or   <vetoable-root base-url="/vetoable">…</vetoable-root>
import { VetoableRoot, define } from './base.js';

define('vetoable-root', VetoableRoot);

export { VetoableRoot, VetoableElement } from './base.js';
export { VetoableChange, type DecidedDetail } from './change/vetoable-change.js';
export { VetoableChangeDialog } from './change/vetoable-change-dialog.js';
export { VetoableChanges, VetoableInbox } from './changes/vetoable-changes.js';
export { VetoableRecordBadge } from './records/vetoable-record-badge.js';
export { VetoableRecordHistory } from './records/vetoable-record-history.js';
export { VetoableAudit } from './audit/vetoable-audit.js';
export { VetoableAgentRuns } from './runs/vetoable-agent-runs.js';
export { VetoableAgentRun } from './runs/vetoable-agent-run.js';
export { VetoableAgents } from './agents/vetoable-agents.js';
export { VetoableReviewRecord } from './review/vetoable-review-record.js';
export { VetoableSettings } from './settings/vetoable-settings.js';
export { VetoableChat } from './chat/vetoable-chat.js';
export { VetoableConsole } from './console/vetoable-console.js';
export { VetoableBell } from './bell/vetoable-bell.js';
export { VetoableAssistant } from './assistant/vetoable-assistant.js';
export { setMessages, en as messagesEn, type Messages, type MessageKey } from './messages.js';
// For hosts: configure() sets the defaults; new VetoableClient({ auth: { token } }) goes on <vetoable-root>.client. The
// shared raw client (getClient) is not exported: only the windows' base reaches it, behind the gesture guard.
export { configure, VetoableClient, recordKey } from '@vetoable/client';

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-root': VetoableRoot;
  }
}
