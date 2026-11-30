/** The plan header's word for its agent cap (stoat#181). */
export function capLabel(cap: { cap: number; inUse: number } | null | undefined): string {
  return cap ? `${cap.inUse} of ${cap.cap} agent${cap.cap === 1 ? '' : 's'}` : 'no agent cap'
}
