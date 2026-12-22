/** The AI mark: violet ✦ + "AI". Everything the assistant did carries it. */
export function AiBadge({ label = 'AI' }: { label?: string }) {
  return (
    <span className="ai-badge" title="Made by an AI assistant">
      <span aria-hidden="true">✦ </span>
      {label}
    </span>
  );
}

/** The assistant's avatar: a violet ✦ disc. */
export function AssistantAvatar({ size = 28 }: { size?: number }) {
  return (
    <span className="ai-avatar" style={{ width: size, height: size, fontSize: size * 0.5 }} aria-hidden="true">
      ✦
    </span>
  );
}
