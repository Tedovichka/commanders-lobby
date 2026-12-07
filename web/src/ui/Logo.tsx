/** The mark of the client: two chevrons, amber over white, as the Paths of the desktop client draw it. */
export function Mark({ size }: { size: 30 | 52 | 121 }) {
  const paths = {
    30: { stroke: 3, top: 'M4,20 L15,8 L26,20', bottom: 'M8,25 L15,17 L22,25' },
    52: { stroke: 5, top: 'M7,35 L26,14 L45,35', bottom: 'M14,43 L26,30 L38,43' },
    121: { stroke: 11, top: 'M16.5,82.5 L60.5,33 L104.5,82.5', bottom: 'M33,99 L60.5,68.75 L88,99' },
  }[size];
  return (
    <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`} fill="none" strokeLinejoin="round" aria-hidden="true" style={{ flex: 'none' }}>
      <path d={paths.top} stroke="var(--accent)" strokeWidth={paths.stroke} />
      <path d={paths.bottom} stroke="var(--text)" strokeWidth={paths.stroke} />
    </svg>
  );
}
