import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { isTaken, type GameInfo, type MapInfo, type SlotInfo } from '../contracts';
import { mapArt } from '../maps';
import { startSpots, type MapPicture } from '../mapArt';
import { useEngine } from '../hooks';
import { colorOf } from '../text';

interface Props {
  map: MapInfo | null;
  maxPlayers: number;
  slots: SlotInfo[];
  height: number;
  /** A click on a start, when the player may place someone there. */
  onPick?: (start: number) => void;
  /** A right click on a start, to free it. */
  onClear?: (start: number) => void;
  canPick?: (start: number) => boolean;
  /** The game of the room, whose colors fill the starts; Zero Hour's without one. */
  roomGame?: GameInfo | null;
}

/**
 * MapPreview of the desktop client: the picture of the map fitted into the box, or a sketch without
 * one; supplies as diamonds, tech buildings as squares; the starts as empty rings, or filled with the
 * color of whoever takes them and the number of their place in the list (a color alone is not
 * clear, and a random one has none).
 */
export function MapPreview({ map, maxPlayers, slots, height, onPick, onClear, canPick, roomGame }: Props) {
  const game = useEngine();
  const [picture, setPicture] = useState<MapPicture | null>(null);
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: 0, height });

  useEffect(() => {
    let live = true;
    setPicture(null);
    if (map)
      void mapArt.get(map).then((p) => live && setPicture(p));
    return () => {
      live = false;
    };
  }, [map?.id, game.dataChecksum]);

  useLayoutEffect(() => {
    const element = box.current;
    if (!element)
      return;
    const measure = () => setSize({ width: element.clientWidth, height: element.clientHeight });
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  // The picture keeps its proportions in the middle of the box.
  let area = { left: 0, top: 0, width: size.width, height: size.height };
  if (picture?.image && picture.width > 0 && picture.height > 0 && size.width > 0) {
    const scale = Math.min(size.width / picture.width, size.height / picture.height);
    const width = picture.width * scale;
    const h = picture.height * scale;
    area = { left: (size.width - width) / 2, top: (size.height - h) / 2, width, height: h };
  }

  const slotByStart = new Map<number, SlotInfo>();
  for (const slot of slots)
    if (isTaken(slot) && slot.startPosition >= 0 && !slotByStart.has(slot.startPosition))
      slotByStart.set(slot.startPosition, slot);
  const spots = startSpots(maxPlayers, picture);
  const marker = maxPlayers > 8 ? 18 : 28;

  return (
    <div className="map-preview" ref={box} style={{ height }}>
      {!picture?.image && <div className="sketch" />}
      <div className="area" style={area}>
        {picture?.image && <img src={picture.image} alt="" draggable={false} />}
        {picture?.supplies.map((p, i) => <span key={'s' + i} className="supply" style={{ left: `${p.x * 100}%`, top: `${p.y * 100}%` }} />)}
        {picture?.techs.map((p, i) => <span key={'t' + i} className="tech" style={{ left: `${p.x * 100}%`, top: `${p.y * 100}%` }} />)}
        {spots.map((p, i) => {
          const slot = slotByStart.get(i) ?? null;
          const background = slot ? (slot.color >= 0 ? colorOf(slot.color, roomGame) : '#8A95A3') : null;
          const can = !!onPick && (canPick?.(i) ?? true);
          return (
            <button
              key={i}
              type="button"
              className={'start' + (slot ? ' taken' : '') + (can ? ' can' : '')}
              style={{
                left: `${p.x * 100}%`, top: `${p.y * 100}%`, width: marker, height: marker,
                ...(background ? {
                  background, color: textOn(background), display: 'grid', placeItems: 'center',
                  font: `700 ${marker > 20 ? 15 : 11}px/1 var(--display)`,
                } : {}),
              }}
              tabIndex={can ? 0 : -1}
              onClick={() => can && onPick?.(i)}
              onContextMenu={(e) => {
                e.preventDefault();
                onClear?.(i);
              }}
            >
              {slot ? slot.index + 1 : null}
            </button>
          );
        })}
      </div>
    </div>
  );
}

/** Dark or white text, whichever reads on this color of a player (#RRGGBB). */
function textOn(hex: string): string {
  const value = parseInt(hex.slice(1), 16);
  const r = (value >> 16) & 255, g = (value >> 8) & 255, b = value & 255;
  return 0.299 * r + 0.587 * g + 0.114 * b > 150 ? '#0D1015' : '#FFFFFF';
}
