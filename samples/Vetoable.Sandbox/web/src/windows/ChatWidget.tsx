// The shop's support chat. The assistant is a visible character with an AI
// mark and a "typing…" indicator. In scene 1 the complaint types itself; a
// click in the field stops that and the visitor can write their own.
import { errorText } from '../api/gesture';
import { withGesture } from '../api/gesture';
import type { ChatAnswer } from '../api/types';
import { useContext, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { AiBadge, AssistantAvatar } from '../components/AiBadge';
import { AppTag, PART_NOTES, PartsContext } from '../components/Parts';
import { prefersReducedMotion } from '../lib/motion';
import { chatMessages, isComplaint, useSandboxCtx, type ChatMessage } from '../state/context';

export interface Autoplay {
  text: string;
  /** ms after mount when typing starts, and when Send is pressed. */
  typeAt: number;
  sendAt: number;
}

export function ChatWidget({
  orderId,
  autoplay,
  onSent,
  focusComplaintId,
}: {
  orderId: number;
  autoplay?: Autoplay | null;
  onSent?: (complaintId: string) => void;
  /** Only show this conversation (story); otherwise all for the order. */
  focusComplaintId?: string | null;
}) {
  const { api, data } = useSandboxCtx();
  const { story } = useContext(PartsContext);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [auto, setAuto] = useState(!!autoplay);
  // Answers to messages that filed nothing (not understood, not English, already done): kept on this page only, each in the
  // chat of the order it was written in - switching orders never carries them over (QA pass 6, P16).
  const [allLocal, setLocal] = useState<(ChatMessage & { suggestions?: string[]; orderId: number })[]>([]);
  const local = allLocal.filter((l) => l.orderId === orderId);
  const inputId = useId();
  const logRef = useRef<HTMLOListElement>(null);

  const ids = new Set(
    focusComplaintId ? [focusComplaintId] : data.feed.filter(isComplaint).filter((c) => c.orderId === orderId).map((c) => c.complaintId),
  );
  type Line = ChatMessage & { suggestions?: string[] };
  const messages: Line[] = [...chatMessages(data, ids), ...local].sort((a, b) => (a.at < b.at ? -1 : a.at > b.at ? 1 : 0));
  const last = messages[messages.length - 1];
  const lastLocalId = local.length ? local[local.length - 1]!.id : null;
  const typing = busy || (!!last && last.from === 'customer');

  /** The visitor's message (Send, Enter, a chip): their gesture. The scene-1 autoplay goes through the named exception. */
  const send = (value: string) => post(value, () => api.chat(orderId, value.trim()));
  const post = async (value: string, request: () => Promise<ChatAnswer>) => {
    const t = value.trim();
    if (!t || busy) return;
    setBusy(true);
    setError(null);
    try {
      // The server reads the message first (the script's own rules): no amount is guessed here, and nothing is filed
      // for a message the script does not understand.
      const answer = await request();
      setText('');
      if (answer.understood && answer.complaintId) onSent?.(answer.complaintId);
      else {
        const now = new Date().toISOString();
        setLocal((l) => [
          ...l,
          { id: `local-${l.length}-c`, at: now, complaintId: null, from: 'customer', text: t, orderId },
          { id: `local-${l.length}-a`, at: now + '~', complaintId: null, from: 'assistant', text: answer.reply ?? '', suggestions: answer.suggestions, orderId },
        ]);
      }
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  };
  // The story's scene-1 message, typed in view: the one request the sandbox makes without a gesture (api/gesture.ts).
  const sendSceneOne = (value: string) => post(value, () => api.sendSceneOneMessage());
  const sendRef = useRef(sendSceneOne);
  sendRef.current = sendSceneOne;

  // Replies that filed nothing live on this page only: a new sandbox (reset, replay, another tab's cell) starts clean (QA G1).
  const cell = data.cellId;
  const shownCell = useRef(cell);
  useEffect(() => {
    if (shownCell.current === cell) return;
    shownCell.current = cell;
    setLocal([]);
    setError(null);
  }, [cell]);

  // The scene-1 message types itself once per sandbox, when the story offers it - also if that is only later, when a tab
  // opened in the background becomes visible (QA G3).
  const typedFor = useRef<string | null>(autoplay ? cell : null);
  useEffect(() => {
    if (autoplay && typedFor.current !== cell) {
      typedFor.current = cell;
      setAuto(true);
    }
  }, [autoplay, cell]);

  useEffect(() => {
    if (!autoplay) {
      // The message was sent meanwhile (another tab of this sandbox): drop the half-typed draft (QA N3).
      if (auto) {
        setAuto(false);
        setText('');
      }
      return;
    }
    if (!auto) return;
    const timers: ReturnType<typeof setTimeout>[] = [];
    const instant = prefersReducedMotion();
    const typeFor = autoplay.sendAt - autoplay.typeAt - 200;
    const n = autoplay.text.length;
    if (instant) timers.push(setTimeout(() => setText(autoplay.text), autoplay.typeAt));
    else
      for (let i = 1; i <= n; i += 2)
        timers.push(setTimeout(() => setText(autoplay.text.slice(0, i + 1)), autoplay.typeAt + (typeFor * i) / n));
    timers.push(
      setTimeout(() => {
        setText(autoplay.text);
        setAuto(false);
        void sendRef.current(autoplay.text);
      }, autoplay.sendAt),
    );
    return () => timers.forEach(clearTimeout);
  }, [autoplay, auto]);

  // The newest message in view: on every new message, and on opening the window again (QA m7).
  useLayoutEffect(() => {
    const el = logRef.current;
    if (!el) return;
    el.scrollTop = el.scrollHeight;
    const again = requestAnimationFrame(() => (el.scrollTop = el.scrollHeight));
    return () => cancelAnimationFrame(again);
  }, [messages.length, typing]);

  const stopAuto = () => auto && setAuto(false);

  return (
    <aside className={autoplay ? 'chat chat-enter' : 'chat'} aria-label="Help chat" data-part="app">
      <header className="chat-head">
        <AssistantAvatar />
        <span>
          <b>Northwind Assistant</b> <AiBadge /> <span className="scripted-note">Demo assistant (scripted)</span>
        </span>
        <span className="chat-help">
          <AppTag />
        </span>
        {story && <span className="part-note chat-note">{PART_NOTES.chat}</span>}
      </header>
      <ol className="chat-log" ref={logRef} role="log" aria-live="polite" aria-label="Messages">
        <li className="msg msg-ai">
          <span className="msg-text">Hi! How can I help?</span>
        </li>
        {messages.map((m) => (
          <li key={m.id} className={m.from === 'assistant' ? 'msg msg-ai' : 'msg msg-me'}>
            <span className="vh">{m.from === 'assistant' ? 'Northwind Assistant (AI): ' : 'You: '}</span>
            <span className="msg-text">{m.text}</span>
            {m.suggestions && m.suggestions.length > 0 && m.id === lastLocalId && (
              <span className="chat-suggest" role="group" aria-label="Try one of these">
                {m.suggestions.map((sug) => (
                  <button key={sug} type="button" className="chip" data-action="chat" disabled={busy} onClick={(e) => withGesture(e, () => void send(sug))}>
                    {sug}
                  </button>
                ))}
              </span>
            )}
          </li>
        ))}
        {typing && (
          <li className="msg msg-ai msg-typing" aria-label="The assistant is typing">
            <span className="dots" aria-hidden="true">
              <i />
              <i />
              <i />
            </span>
            <span className="typing-label">typing…</span>
          </li>
        )}
      </ol>
      {error && (
        <p className="chat-error" role="alert">
          {error}
        </p>
      )}
      {/* A submit is never a gesture (a script's requestSubmit() is trusted too): the form only stops navigation; sending is
          the Send button's click or Enter in the field (api/gesture.ts). */}
      <form className="chat-form" onSubmit={(e) => e.preventDefault()}>
        <label htmlFor={inputId} className="vh">
          Your message
        </label>
        <textarea
          id={inputId}
          value={text}
          rows={2}
          maxLength={500}
          placeholder="Type your message…"
          data-action="chat"
          onPointerDown={stopAuto}
          onKeyDown={(e) => {
            stopAuto();
            if (e.key === 'Enter' && !e.shiftKey) {
              e.preventDefault();
              withGesture(e, () => void send(text));
            }
          }}
          onChange={(e) => {
            stopAuto();
            setText(e.target.value);
          }}
        />
        <button
          type="button"
          className="btn primary"
          data-action="chat"
          disabled={busy || !text.trim()}
          onClick={(e) => {
            stopAuto();
            withGesture(e, () => void send(text));
          }}
        >
          Send
        </button>
      </form>
    </aside>
  );
}
