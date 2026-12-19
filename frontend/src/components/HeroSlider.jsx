import React, { useState, useEffect } from 'react';
import { ChevronLeft, ChevronRight, Calendar, MapPin, Ticket, Sparkles } from 'lucide-react';
import { getEventImageUrl } from '../services/api';

export default function HeroSlider({ featuredEvents = [], onSelectEvent }) {
  const [currentIndex, setCurrentIndex] = useState(0);
  const [isPaused, setIsPaused] = useState(false);

  useEffect(() => {
    if (!featuredEvents || featuredEvents.length <= 1 || isPaused) return;
    const interval = setInterval(() => {
      setCurrentIndex((prev) => (prev + 1) % featuredEvents.length);
    }, 6000);
    return () => clearInterval(interval);
  }, [featuredEvents, isPaused]);

  if (!featuredEvents || featuredEvents.length === 0) return null;

  const current = featuredEvents[currentIndex];

  const dateLabel = current.date || (current.startDateUtc
    ? new Date(current.startDateUtc).toLocaleDateString('en-US', { day: 'numeric', month: 'short', year: 'numeric' })
    : '');
  const timeLabel = current.time || (current.startDateUtc
    ? new Date(current.startDateUtc).toLocaleTimeString('en-US', { hour: '2-digit', minute: '2-digit' })
    : '');
  const priceLabel = current.priceRange || (current.startingPrice
    ? `PKR ${Number(current.startingPrice).toLocaleString()}`
    : '');

  const handlePrev = () => {
    setCurrentIndex((prev) => (prev === 0 ? featuredEvents.length - 1 : prev - 1));
  };

  const handleNext = () => {
    setCurrentIndex((prev) => (prev + 1) % featuredEvents.length);
  };

  return (
    <div
      className="hero-slider relative w-full mb-10"
      onMouseEnter={() => setIsPaused(true)}
      onMouseLeave={() => setIsPaused(false)}
    >
      <div className="hero-slide relative min-h-[360px] max-h-[480px] rounded-3xl overflow-hidden shadow-2xl border border-brand-primary/35 bg-surface-canvas">
        {/* Animated Ken Burns Background Image */}
        <img
          key={`bg-${currentIndex}`}
          src={getEventImageUrl(current.banner)}
          alt={current.title}
          className="hero-slide-bg w-full h-full min-h-[360px] object-cover absolute inset-0"
        />

        {/* Dynamic Dark Gradient Overlay */}
        <div
          className="absolute inset-0 flex flex-col justify-end p-6 sm:p-10 md:p-12"
          style={{
            background: `
              linear-gradient(90deg, rgba(6, 16, 23, 0.95) 0%, rgba(6, 16, 23, 0.72) 50%, rgba(6, 16, 23, 0.3) 100%),
              linear-gradient(0deg, rgba(6, 16, 23, 0.95) 0%, rgba(6, 16, 23, 0.2) 60%)
            `
          }}
        >
          <div key={`content-${currentIndex}`} className="hero-slide-content">
            {/* Top Badges Row */}
            <div className="flex items-center gap-2.5 mb-3.5 flex-wrap">
              <span className={`badge ${current.status === 'LIVE' ? 'badge-live' : 'badge-fast'} inline-flex items-center gap-1.5`}>
                <span className="pulse-dot"></span> {current.status}
              </span>

              <span className="badge badge-city inline-flex items-center gap-1">
                <MapPin size={12} /> {current.city}
              </span>

              <span className="inline-flex items-center gap-1.5 px-3 py-1 rounded-lg text-xs font-bold bg-brand-gold/20 text-amber-200 border border-brand-gold/45">
                <Sparkles size={13} className="text-brand-gold" /> FEATURED PASS
              </span>
            </div>

            {/* Main Slide Title */}
            <h1 className="font-display text-2xl sm:text-4xl lg:text-[2.75rem] font-extrabold tracking-tight leading-tight mb-3 text-white max-w-[850px]">
              {current.title}
            </h1>

            {/* Details Strip */}
            <div className="flex flex-wrap items-center gap-5 mb-5 text-slate-300 text-sm sm:text-base font-medium">
              <div className="flex items-center gap-2">
                <Calendar size={16} className="text-brand-primary-light" />
                <span>{dateLabel}{timeLabel ? ` (${timeLabel})` : ''}</span>
              </div>
              <div className="flex items-center gap-2">
                <MapPin size={16} className="text-brand-primary-light" />
                <span>{current?.venue ? String(current.venue).split(',')[0] : (current?.cityName || current?.city || 'Arts Council of Pakistan')}</span>
              </div>
            </div>

            {/* Action Buttons Row */}
            <div className="flex items-center gap-3.5 flex-wrap">
              <button
                onClick={() => onSelectEvent(current)}
                className="btn btn-primary px-6 py-3 text-sm sm:text-base"
              >
                <Ticket size={18} /> {priceLabel ? `Book Tickets from ${priceLabel}` : 'Book Tickets'}
              </button>

              <button
                onClick={() => onSelectEvent(current)}
                className="btn btn-secondary px-5 py-3 text-sm sm:text-base"
              >
                View Event Info
              </button>
            </div>
          </div>
        </div>

        {/* Carousel Arrow Controls */}
        {featuredEvents.length > 1 && (
          <>
            <button
              className="hero-arrow absolute left-4 top-1/2 -translate-y-1/2 bg-surface-canvas/80 hover:bg-surface-card border border-brand-primary/40 hover:border-brand-primary-light text-white rounded-full w-11 h-11 flex items-center justify-center cursor-pointer backdrop-blur-md transition-all duration-200 hover:scale-110 shadow-lg"
              onClick={handlePrev}
              title="Previous Slide"
              aria-label="Previous Slide"
            >
              <ChevronLeft size={22} />
            </button>

            <button
              className="hero-arrow absolute right-4 top-1/2 -translate-y-1/2 bg-surface-canvas/80 hover:bg-surface-card border border-brand-primary/40 hover:border-brand-primary-light text-white rounded-full w-11 h-11 flex items-center justify-center cursor-pointer backdrop-blur-md transition-all duration-200 hover:scale-110 shadow-lg"
              onClick={handleNext}
              title="Next Slide"
              aria-label="Next Slide"
            >
              <ChevronRight size={22} />
            </button>

            {/* Bottom Glass Navigation Indicator Bar */}
            <div className="hero-indicators absolute bottom-4 right-5 flex items-center gap-2 z-10">
              {featuredEvents.map((ev, idx) => {
                const isActive = idx === currentIndex;
                return (
                  <button
                    key={ev.id}
                    onClick={() => setCurrentIndex(idx)}
                    title={`Slide ${idx + 1}: ${ev.title}`}
                    aria-label={`Go to slide ${idx + 1}`}
                    className={`h-2 rounded-full border-0 cursor-pointer transition-all duration-300 relative overflow-hidden ${
                      isActive ? 'w-9 bg-brand-primary shadow-md' : 'w-2.5 bg-white/25 hover:bg-white/45'
                    }`}
                  >
                    {isActive && !isPaused && (
                      <span
                        key={`bar-${currentIndex}`}
                        className="absolute inset-0 bg-brand-primary-light"
                        style={{ animation: 'heroProgressBar 6s linear infinite' }}
                      />
                    )}
                  </button>
                );
              })}
            </div>
          </>
        )}
      </div>
    </div>
  );
}
