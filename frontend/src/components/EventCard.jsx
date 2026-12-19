import React from 'react';
import { Calendar, MapPin, Heart, Info, Grid, Layers, Clock } from 'lucide-react';
import { formatEventDateRange, formatEventStartTime } from '../utils/dateUtils';
import { getEventImageUrl } from '../services/api';
import { isEventExpired, EXPIRED_BADGE_STYLE } from '../utils/statusStyles';

/**
 * EventCard
 * Used across Explore Events, Catalog, and Live Preview Panels (Organizer Wizard & Admin).
 * Arranged in a 3-column responsive grid on desktop (2 on tablet, 1 on mobile).
 * Strictly designed for 1200x500px organizer event banners (2.4 : 1 aspect ratio).
 * Strict rule: ZERO text, overlays, badges, or buttons on top of the banner image.
 * All metadata, status badges, tags, and actions are neatly arranged below the banner.
 */
export default function EventCard({ event, onSelect, isSaved, onToggleSave }) {
  const formattedDate = formatEventDateRange(
    event.startDateUtc || event.startDate || event.date,
    event.endDateUtc || event.endDate
  );
  const formattedTime = formatEventStartTime(
    event.startDateUtc || event.startDate,
    event.time
  );

  const tagsList = event.tags && event.tags.length > 0
    ? event.tags.map(t => typeof t === 'string' ? t : (t.name || String(t)))
    : (event.tag ? [event.tag] : ['Event']);

  const venueName = (event?.venueName || event?.venue) 
    ? String(event.venueName || event.venue).split(',')[0].trim() 
    : 'Arts Council of Pakistan';

  const cityName = event?.cityName || event?.city || 'Karachi';

  const rawStatus = typeof event?.status === 'string' 
    ? event.status 
    : (event?.status === 1 ? 'Live' : event?.status === 2 ? 'Completed' : event?.status === 3 ? 'Cancelled' : String(event?.status || 'Live'));
  const expired = isEventExpired(event);
  const statusUpper = expired ? 'EXPIRED' : rawStatus.toUpperCase();
  const isClosed = statusUpper === 'CLOSED';
  const isSoldOut = statusUpper === 'SOLD OUT' || statusUpper === 'SOLDOUT';
  const isLive = statusUpper === 'LIVE';

  return (
    <article
      className="glass-card event-card w-full mx-auto flex flex-col h-full cursor-pointer overflow-hidden rounded-2xl border border-brand-primary/25 hover:border-brand-primary-light/60 bg-surface-card/95 shadow-lg hover:-translate-y-1 transition-all duration-300"
      onClick={() => onSelect && onSelect(event)}
    >
      {/* Strict 1200x500px Event Banner (2.4 : 1 aspect ratio, zero overlays) */}
      <div className="event-card-banner event-card-image relative w-full aspect-[1200/500] overflow-hidden bg-surface-canvas shrink-0">
        <img
          src={getEventImageUrl(event.banner)}
          alt={`${event.title || 'Event'} live event banner - ${cityName}`}
          loading="lazy"
          decoding="async"
          className="w-full h-full aspect-[1200/500] object-cover block transition-transform duration-500 hover:scale-[1.025]"
        />
      </div>

      {/* Content Body */}
      <div className="event-card-body p-4 sm:p-5 flex flex-col gap-3 flex-1 min-w-0">
        {/* Top Badges & Save Action Row */}
        <div className="flex items-center justify-between flex-wrap gap-2">
          <div className="flex items-center gap-1.5 flex-wrap">
            <span
              className={`badge inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-[11px] font-bold ${
                isLive ? 'badge-live' : isClosed ? 'badge-closed' : isSoldOut ? 'badge-soldout' : expired ? '' : 'badge-fast'
              }`}
              style={expired ? EXPIRED_BADGE_STYLE : undefined}
            >
              {!isClosed && !isSoldOut && !expired && <span className="pulse-dot"></span>} {expired ? 'Expired' : rawStatus}
            </span>

            {tagsList.slice(0, 2).map((tag, idx) => (
              <span
                key={idx}
                className="inline-flex items-center gap-1 px-2.5 py-1 rounded-lg text-xs font-bold bg-brand-primary/15 text-brand-primary-light border border-brand-primary/35 tracking-wide"
              >
                {tag}
              </span>
            ))}

            <span className="inline-flex items-center gap-1 px-2 py-1 rounded-lg text-[11px] font-semibold bg-white/5 text-slate-400 border border-white/10">
              {event.ticketingType === 'mapped' ? <Grid size={12} className="text-brand-primary-light" /> : <Layers size={12} className="text-brand-primary-light" />}
              <span>{event.ticketingType === 'mapped' ? 'Mapped Seating' : 'Tiered Passes'}</span>
            </span>
          </div>

          {onToggleSave && (
            <button
              type="button"
              onClick={(e) => {
                e.stopPropagation();
                onToggleSave(event.id);
              }}
              title={isSaved ? 'Remove from saved events' : 'Save this event'}
              aria-label={isSaved ? 'Remove from saved events' : 'Save this event'}
              className={`w-8 h-8 rounded-full flex items-center justify-center cursor-pointer transition-transform duration-200 hover:scale-110 shrink-0 border ${
                isSaved
                  ? 'bg-red-500/15 border-red-500/45 text-red-500'
                  : 'bg-white/5 border-white/15 text-white'
              }`}
            >
              <Heart size={16} fill={isSaved ? '#ef4444' : 'none'} />
            </button>
          )}
        </div>

        {/* Location Row */}
        <div className="flex items-center gap-1.5 text-slate-400 text-xs sm:text-[13px] font-medium min-w-0">
          <MapPin size={15} className="text-brand-primary shrink-0" />
          <span className="truncate">{cityName} • {venueName}</span>
        </div>

        {/* Title */}
        <h3 className="font-display text-lg font-extrabold tracking-tight text-white leading-snug line-clamp-2 min-h-[2.7em]">
          {event.title}
        </h3>

        {/* Date & Time Row */}
        <div className="flex flex-wrap items-center gap-2.5">
          <div className="flex items-center gap-1.5 text-slate-300 text-xs sm:text-[13px] font-medium">
            <Calendar size={15} className="text-brand-primary shrink-0" />
            <span>{formattedDate}</span>
          </div>

          <div className="inline-flex items-center gap-1.5 bg-brand-primary/15 text-brand-primary-light px-2 py-1 rounded-md text-xs font-semibold border border-brand-primary/30">
            <Clock size={12} className="shrink-0" />
            <span>{formattedTime}</span>
          </div>
        </div>

        {/* Bottom Pricing & CTA Footer */}
        <div className="event-card-footer mt-auto pt-3.5 border-t border-white/10 flex items-center justify-between gap-3 flex-wrap">
          <div>
            <span className="block text-[11px] text-slate-400 uppercase tracking-wider font-semibold">
              Starting From
            </span>
            <span className="font-display text-xl font-extrabold text-brand-primary-light">
              PKR {(event.startingPrice || 0).toLocaleString()}
            </span>
          </div>

          <button
            type="button"
            onClick={(e) => {
              e.stopPropagation();
              if (onSelect) onSelect(event);
            }}
            className="btn btn-primary btn-mobile-block px-4 py-2.5 text-sm inline-flex items-center gap-1.5 rounded-xl"
          >
            <Info size={15} /> View Details
          </button>
        </div>
      </div>
    </article>
  );
}
