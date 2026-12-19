/**
 * Shared lifecycle & expiration helpers for Events, EventShows, and TicketTiers.
 * Keeps status normalization, date-time eligibility checks, and badge styling
 * in one reusable module.
 */

export function parseUtcMs(dateValue) {
  if (!dateValue) return null;
  const ms = new Date(dateValue).getTime();
  return Number.isNaN(ms) ? null : ms;
}

export function canExpireAt(endDateValue, startDateValue = null, nowMs = Date.now()) {
  const effectiveMs = parseUtcMs(endDateValue) ?? parseUtcMs(startDateValue);
  return effectiveMs !== null && nowMs >= effectiveMs;
}

export function isEventExpired(ev, nowMs = Date.now()) {
  if (!ev) return false;
  if (String(ev.status || '').trim().toUpperCase() === 'EXPIRED') return true;
  return canExpireAt(ev.endDateUtc, ev.startDateUtc, nowMs);
}

export function isShowExpired(show, nowMs = Date.now()) {
  if (!show) return false;
  if (show.isExpired || String(show.status || '').trim().toUpperCase() === 'EXPIRED') return true;
  return canExpireAt(show.endTimeUtc, show.startTimeUtc, nowMs);
}

export function isTierExpired(tier, show = null, ev = null, nowMs = Date.now()) {
  if (!tier) return false;
  if (String(tier.status || '').replace(/\s+/g, '').toUpperCase() === 'EXPIRED') return true;
  if (show && isShowExpired(show, nowMs)) return true;
  if (ev && isEventExpired(ev, nowMs)) return true;
  return false;
}

export const EXPIRED_BADGE_STYLE = {
  background: 'rgba(148, 163, 184, 0.16)',
  color: '#cbd5e1',
  border: '1px solid rgba(148, 163, 184, 0.35)'
};

export const LOCKED_BUTTON_STYLE = {
  opacity: 0.45,
  cursor: 'not-allowed',
  pointerEvents: 'none'
};
