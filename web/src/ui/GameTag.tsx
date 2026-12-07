import type { CSSProperties, ReactNode } from 'react';
import type { GameInfo } from '../contracts';
import { gameIcon, gameOf } from '../games';

/** The tag of a game, in its colors: wherever a room or a match is named. Long names end in an ellipsis. */
export function GameTag({ game, style }: { game: string | undefined | null; style?: CSSProperties }) {
  const info = gameOf(game);
  const { background, border, text } = info.colors;
  return <span className="game-tag" style={{ background, borderColor: border, color: text, ...style }} title={info.name}>{info.tag}</span>;
}

/** A game's picture at the size given; for a game without one, what is given instead (its initials), or nothing. */
export function GameIcon({ game, size, className = 'game-icon', children }: { game: GameInfo; size: number; className?: string; children?: ReactNode }) {
  const icon = gameIcon(game);
  return icon ? <img className={className} src={icon} width={size} height={size} alt="" draggable={false} /> : <>{children}</>;
}

/** The small square of a game's color, in the choices of a game. */
export function GameSwatch({ game }: { game: string }) {
  return <span className="game-swatch" style={{ background: gameOf(game).colors.swatch }} />;
}
