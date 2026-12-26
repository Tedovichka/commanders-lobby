import { useEffect, useRef, useState, type FormEvent } from 'react';
import { lobby } from '../lobby';
import { useLobby } from '../hooks';
import { t } from '../text';

const time = (at: string) => {
  const date = new Date(at);
  return Number.isNaN(date.getTime()) ? '' : `${String(date.getHours()).padStart(2, '0')}:${String(date.getMinutes()).padStart(2, '0')}`;
};

/** The lines of a channel, scrolled to the newest, as the chats of HomeView and RoomView. */
export function ChatLines({ channel, times }: { channel: string; times: boolean }) {
  const view = useLobby();
  // The lobby sends none of a player whom this one banned; those that came before the ban go here.
  const messages = (view.chat[channel] ?? []).filter((m) => !view.bans.some((b) => b.login === m.from));
  const list = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const element = list.current;
    if (element)
      element.scrollTop = element.scrollHeight;
  }, [messages.length]);
  return (
    <div className="grow scroll" ref={list}>
      {messages.length === 0 && <span className="faint">{t('MatchChat.Empty')}</span>}
      {messages.map((m, i) => (
        <div key={i} className="chat-line" style={times ? undefined : { marginBottom: 6 }}>
          {times && <><span className="time">{time(m.at)}</span>{'  '}</>}
          <span className="from">{m.from}:</span>{'  '}
          <span className="text">{m.text}</span>
        </div>
      ))}
    </div>
  );
}

/** The field of a chat: Enter sends. */
export function ChatInput({ channel, button }: { channel: string; button: boolean }) {
  const [text, setText] = useState('');
  async function send(event: FormEvent) {
    event.preventDefault();
    const message = text.trim();
    if (!message)
      return;
    if ((await lobby.run(() => lobby.sendChat(channel, message))) !== undefined)
      setText('');
  }
  return (
    <form className="row" style={{ gap: 10 }} onSubmit={send}>
      <input className="input grow" style={{ minHeight: button ? 42 : 40, fontSize: 15 }} value={text} onChange={(e) => setText(e.target.value)}
        placeholder={t('Common.Message')} maxLength={300} />
      {button && <button className="btn secondary" style={{ height: 42 }}>{t('Common.Send')}</button>}
    </form>
  );
}
