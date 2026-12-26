import { useEffect, useState, useSyncExternalStore, type ReactNode } from 'react';
import { Channels, type GameInfo } from '../contracts';
import { gameIcon, playable } from '../games';
import { useLobby } from '../hooks';
import { lobby } from '../lobby';
import { LANGUAGES, languageStore, t } from '../text';
import { Bans } from './Bans';
import { ChatInput, ChatLines } from './Chat';

const CHANNEL_KEY = 'commanders.chatChannel';

function keptChannel(): string {
  try {
    return window.localStorage.getItem(CHANNEL_KEY) ?? Channels.global;
  } catch {
    return Channels.global;
  }
}

/** A channel of the list: its mark, its name, and the lines that came while the player looked at another one. */
function ChannelButton({ channel, active, name, mark, unread, onPick }: {
  channel: string;
  active: boolean;
  name: string;
  mark: ReactNode;
  unread: number;
  onPick: (channel: string) => void;
}) {
  return (
    <button type="button" className={'channel' + (active ? ' active' : '')} aria-current={active ? 'true' : undefined} onClick={() => onPick(channel)}>
      {mark}
      <span className="ellipsis grow">{name}</span>
      {unread > 0 && !active && <span className="unread">{unread > 99 ? '99+' : unread}</span>}
    </button>
  );
}

const gameMark = (game: GameInfo) => {
  const icon = gameIcon(game);
  return icon ? <img className="channel-icon" src={icon} width={18} height={18} alt="" /> : <span className="game-swatch" style={{ background: game.colors.swatch }} />;
};

/**
 * HomeView: the chat of the lobby, and who is online. The chat has channels: the general one, one for
 * each language of the lobby, the player's own first, and one for each game. A channel shows its talk from before the
 * page came; the others count the lines that come meanwhile.
 */
export function Home() {
  const view = useLobby();
  const language = useSyncExternalStore(languageStore.subscribe, languageStore.get);
  const [channel, setChannel] = useState(keptChannel);
  const [bansOpen, setBansOpen] = useState(false);
  const games = playable(view.games);
  const languages = [...LANGUAGES].sort((a, b) => Number(b.code === language) - Number(a.code === language));

  // A kept channel of a game that the lobby no longer has goes back to the general one.
  const known = channel === Channels.global || LANGUAGES.some((l) => Channels.language(l.code) === channel)
    || games.some((g) => Channels.game(g.id) === channel) || games.length === 0;
  const shown = known ? channel : Channels.global;

  useEffect(() => {
    lobby.showChannel(shown);
    void lobby.loadChatHistory(shown);
    return () => lobby.showChannel(null);
  }, [shown, view.phase]);

  const pick = (next: string) => {
    setChannel(next);
    try {
      window.localStorage.setItem(CHANNEL_KEY, next);
    } catch {
      // The general channel next visit.
    }
  };
  const unread = (c: string) => view.unread[c] ?? 0;
  const languageOf = LANGUAGES.find((l) => Channels.language(l.code) === shown);
  const gameOfChannel = games.find((g) => Channels.game(g.id) === shown);
  const title = languageOf ? languageOf.name : gameOfChannel ? gameOfChannel.name : t('Chat.General');

  return (
    <>
      <div className="home">
        <section className="card chat-card">
          <nav className="channels" aria-label={t('Chat.Channels')}>
            <ChannelButton channel={Channels.global} active={shown === Channels.global} name={t('Chat.General')} unread={unread(Channels.global)} onPick={pick}
              mark={<span className="channel-hash" aria-hidden="true">#</span>} />
            <span className="label channel-group">{t('Chat.Languages')}</span>
            {languages.map((l) => (
              <ChannelButton key={l.code} channel={Channels.language(l.code)} active={shown === Channels.language(l.code)} name={l.name}
                unread={unread(Channels.language(l.code))} onPick={pick}
                mark={<img className="flag" src={`/flags/${l.flag}.svg`} width={20} height={15} alt="" />} />
            ))}
            {games.length > 0 && <span className="label channel-group">{t('Chat.Games')}</span>}
            {games.map((g) => (
              <ChannelButton key={g.id} channel={Channels.game(g.id)} active={shown === Channels.game(g.id)} name={g.name}
                unread={unread(Channels.game(g.id))} onPick={pick} mark={gameMark(g)} />
            ))}
          </nav>
          <div className="chat-main">
            <div className="row chat-title">
              {languageOf && <img className="flag" src={`/flags/${languageOf.flag}.svg`} width={24} height={18} alt="" />}
              {gameOfChannel && gameMark(gameOfChannel)}
              <span className="h3 ellipsis" lang={languageOf?.code} style={{ fontSize: 22 }}>{title}</span>
            </div>
            <div className="grow stack" style={{ minHeight: 0 }}>
              <ChatLines channel={shown} times />
            </div>
            <ChatInput channel={shown} button />
          </div>
        </section>
        <section className="card stack" style={{ padding: 22 }}>
          <span className="h3" style={{ fontSize: 22, marginBottom: 12 }}>{t('Home.Online')}</span>
          <div className="grow scroll">
            {[...view.online].sort((a, b) => a.localeCompare(b)).map((name) => (
              <div key={name} className="online-row">
                <span className="dot" />
                <span>{name}</span>
              </div>
            ))}
          </div>
          {view.bans.length > 0 && (
            <button type="button" className="btn secondary bans" onClick={() => setBansOpen(true)}>
              <span className="ellipsis">{t('Home.Banned')}</span>
              <span className="faint">{view.bans.length}</span>
            </button>
          )}
        </section>
      </div>
      {bansOpen && <Bans bans={view.bans} onClose={() => setBansOpen(false)} />}
    </>
  );
}
