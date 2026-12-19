import React, { useState, useEffect } from 'react';
import { PlusCircle, User, Music, Calendar, Menu, X, ShieldCheck, Building2, LogIn, LogOut, FileText } from 'lucide-react';
import { getUserImageUrl } from '../services/api';

export default function Navbar({
  selectedCity,
  onSelectCity,
  searchQuery,
  onSearchChange,
  activeView,
  onNavigate,
  savedTicketsCount,
  currentRole = 'customer',
  onSelectRole,
  currentUser = null,
  onOpenAuthModal,
  onLogout,
  cities = []
}) {
  const [isMobileMenuOpen, setIsMobileMenuOpen] = useState(false);
  const [imgError, setImgError] = useState(false);

  useEffect(() => {
    setImgError(false);
  }, [currentUser?.imageUrl, currentUser?.avatar, currentUser?.id]);

  const userImgUrl = (currentUser?.imageUrl || currentUser?.avatar)
    ? getUserImageUrl(currentUser.imageUrl || currentUser.avatar)
    : '';
  const showUserImage = Boolean(userImgUrl && !imgError);

  const getInitials = (user) => {
    if (!user) return 'U';
    const name = user.fullName || user.name || (user.role === 'admin' ? 'Super Admin' : 'User');
    const parts = name.trim().split(/\s+/);
    if (parts.length >= 2 && parts[0] && parts[1]) {
      return (parts[0][0] + parts[1][0]).toUpperCase();
    }
    return (name.trim()[0] || 'U').toUpperCase();
  };

  const handleNavClick = (view) => {
    onNavigate(view);
    setIsMobileMenuOpen(false);
  };

  const handleListEventClick = () => {
    setIsMobileMenuOpen(false);
    if (!currentUser) {
      if (onOpenAuthModal) onOpenAuthModal('organizer');
      return;
    }
    if (currentUser.role !== 'organizer' && currentUser.role !== 'admin') {
      return;
    }
    onNavigate('organizer-wizard');
  };

  const navTabClass = (isActive) =>
    `inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-[13px] font-semibold transition-all duration-200 cursor-pointer border ${
      isActive
        ? 'bg-brand-primary/20 text-brand-primary-light border-brand-primary-light/35'
        : 'bg-transparent text-slate-300 border-transparent hover:text-white hover:bg-white/5'
    }`;

  const roleAccentBorder =
    currentUser?.role === 'admin'
      ? 'border-brand-gold'
      : currentUser?.role === 'organizer'
        ? 'border-brand-primary-light'
        : 'border-emerald-400';

  return (
    <header className="navbar-header sticky top-0 z-50 bg-surface-canvas/90 backdrop-blur-xl border-b border-brand-primary/30 shadow-md">
      <div className="max-w-[1440px] mx-auto px-4 h-[74px] flex items-center justify-between gap-2">
        {/* Brand Logo & Tagline (Untouched Asset) */}
        <div
          className="navbar-brand flex items-center gap-2.5 cursor-pointer shrink-0 transition-transform duration-200 hover:scale-[1.01]"
          onClick={() => {
            if (currentRole === 'organizer') handleNavClick('organizer');
            else if (currentRole === 'admin') handleNavClick('admin');
            else handleNavClick('explore');
          }}
        >
          <img
            src="/logo-icon.png"
            alt="EventLand Logo"
            className="h-[38px] w-auto object-contain shrink-0"
          />
          <div className="flex flex-col justify-center">
            <div className="font-display text-xl font-black tracking-tight text-white leading-none whitespace-nowrap capitalize">
              Event <span className="text-brand-primary-light">Land</span>
            </div>
            <div className="font-body text-[8.5px] text-brand-gold font-extrabold tracking-[0.1em] uppercase whitespace-nowrap mt-0.5">
              DISCOVER | BOOK | EXPERIENCE
            </div>
          </div>
        </div>

        {/* Desktop Navigation Links */}
        <nav className="desktop-only flex items-center gap-1.5 shrink-0">
          <button onClick={() => handleNavClick('explore')} className={navTabClass(activeView === 'explore')}>
            <Calendar size={14} /> Explore
          </button>

          <button onClick={() => handleNavClick('artists')} className={navTabClass(activeView === 'artists')}>
            <Music size={14} /> Artists
          </button>

          {/* Authenticated-only links: My Tickets & Unpaid Invoices */}
          {currentUser && (
            <>
              <button
                onClick={() => handleNavClick('my-tickets')}
                className={`relative ${navTabClass(activeView === 'my-tickets')}`}
              >
                <User size={14} /> My Tickets
                {savedTicketsCount > 0 && (
                  <span className="absolute -top-1 -right-1 bg-brand-primary text-white rounded-full w-4 h-4 text-[10px] font-extrabold flex items-center justify-center">
                    {savedTicketsCount}
                  </span>
                )}
              </button>

              <button
                onClick={() => handleNavClick('unpaid-invoices')}
                className={`inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-[13px] font-semibold transition-all duration-200 cursor-pointer border ${
                  activeView === 'unpaid-invoices'
                    ? 'bg-brand-gold/20 text-amber-300 border-brand-gold/45'
                    : 'bg-transparent text-slate-300 border-transparent hover:text-amber-200 hover:bg-white/5'
                }`}
              >
                <FileText size={14} className="text-brand-gold" /> Unpaid Invoices
              </button>
            </>
          )}

          {/* Organizer Portal */}
          {currentUser && currentUser.role === 'organizer' && (
            <button
              onClick={() => handleNavClick('organizer')}
              className={`inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-[13px] font-bold transition-all duration-200 cursor-pointer border border-brand-primary/40 text-brand-primary-light ${
                activeView === 'organizer' ? 'bg-brand-primary/25' : 'bg-brand-primary/15 hover:bg-brand-primary/25'
              }`}
            >
              <Building2 size={14} /> Organizer Portal
            </button>
          )}

          {/* Super Admin Console */}
          {currentUser && currentUser.role === 'admin' && (
            <button
              onClick={() => handleNavClick('admin')}
              className={`inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-[13px] font-bold transition-all duration-200 cursor-pointer border border-brand-gold/45 text-amber-300 ${
                activeView === 'admin' ? 'bg-brand-gold/25' : 'bg-brand-gold/15 hover:bg-brand-gold/25'
              }`}
            >
              <ShieldCheck size={14} /> Admin Console
            </button>
          )}

          {(!currentUser || currentUser.role === 'organizer' || currentUser.role === 'admin') && (
            <button
              onClick={handleListEventClick}
              className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl text-[13px] font-bold bg-brand-primary hover:bg-brand-primary-hover text-white border border-brand-primary-light/30 transition-all cursor-pointer"
            >
              <PlusCircle size={14} /> List Event
            </button>
          )}

          {/* User Auth Profile Badge / Sign In Button */}
          {currentUser ? (
            <div className="flex items-center gap-1.5 ml-1">
              <div
                title={`Signed in as ${currentUser?.fullName || currentUser?.name || 'User'} (${currentUser.role || 'Customer'})`}
                className={`inline-flex items-center gap-2 rounded-full py-0.5 pl-0.5 pr-3 text-xs font-bold text-white border ${
                  currentUser.role === 'admin'
                    ? 'bg-brand-gold/15 border-brand-gold/45'
                    : 'bg-brand-primary/15 border-brand-primary/40'
                }`}
              >
                {showUserImage ? (
                  <img
                    src={userImgUrl}
                    alt={currentUser.fullName || currentUser.name || 'User Profile'}
                    onError={() => setImgError(true)}
                    className={`w-8 h-8 rounded-full object-cover border-[1.5px] shrink-0 ${roleAccentBorder}`}
                  />
                ) : (
                  <div
                    className={`w-8 h-8 rounded-full bg-brand-deep border-[1.5px] flex items-center justify-center text-white font-extrabold text-xs shrink-0 tracking-wide ${roleAccentBorder}`}
                  >
                    {getInitials(currentUser)}
                  </div>
                )}
                <span className="max-w-[110px] truncate">
                  {(currentUser?.name || currentUser?.fullName || 'User').split(' ')[0]}
                </span>
              </div>
              <button
                onClick={onLogout}
                title="Sign Out"
                aria-label="Sign Out"
                className="w-8 h-8 rounded-full bg-red-500/15 hover:bg-red-500/25 text-red-400 border border-red-500/30 flex items-center justify-center cursor-pointer transition-colors"
              >
                <LogOut size={13} />
              </button>
            </div>
          ) : (
            <button
              onClick={() => onOpenAuthModal && onOpenAuthModal()}
              className="inline-flex items-center gap-1.5 px-3.5 py-2 ml-1 rounded-xl text-[13px] font-bold bg-brand-primary hover:bg-brand-primary-hover text-white border border-brand-primary-light/30 transition-all cursor-pointer"
            >
              <LogIn size={14} /> Sign In
            </button>
          )}
        </nav>

        {/* Mobile Hamburger Menu Toggle Button */}
        <button
          onClick={() => setIsMobileMenuOpen(!isMobileMenuOpen)}
          aria-label={isMobileMenuOpen ? 'Close menu' : 'Open menu'}
          className="mobile-only bg-white/8 border border-brand-primary/35 text-white rounded-xl p-2 cursor-pointer items-center justify-center"
        >
          {isMobileMenuOpen ? <X size={24} className="text-brand-primary-light" /> : <Menu size={24} />}
        </button>
      </div>

      {/* Mobile Menu Dropdown Drawer */}
      {isMobileMenuOpen && (
        <div className="mobile-only animate-slide-down flex-col bg-surface-canvas/98 backdrop-blur-xl border-b border-brand-primary/35 shadow-2xl px-4 py-5 gap-3">
          <div className="flex flex-col gap-2">
            <button
              onClick={() => handleNavClick('explore')}
              className="btn btn-secondary justify-start px-4 py-3 min-h-[44px]"
            >
              <Calendar size={18} className="text-brand-primary-light" /> Explore Events
            </button>

            <button
              onClick={() => handleNavClick('artists')}
              className="btn btn-secondary justify-start px-4 py-3"
            >
              <Music size={18} className="text-brand-primary-light" /> Artists Bookings
            </button>

            {currentUser && (
              <>
                <button
                  onClick={() => handleNavClick('my-tickets')}
                  className="btn btn-secondary justify-start px-4 py-3"
                >
                  <User size={18} className="text-brand-primary-light" /> My Saved Tickets ({savedTicketsCount})
                </button>

                <button
                  onClick={() => handleNavClick('unpaid-invoices')}
                  className="btn btn-secondary justify-start px-4 py-3"
                >
                  <FileText size={18} className="text-brand-gold" /> Unpaid Invoices
                </button>
              </>
            )}

            {currentUser && (currentUser.role === 'organizer' || currentUser.role === 'admin') && (
              <button
                onClick={() => handleNavClick('organizer')}
                className="btn btn-secondary justify-start px-4 py-3"
              >
                <Building2 size={18} className="text-brand-primary-light" /> Organizer Portal
              </button>
            )}

            {currentUser && currentUser.role === 'admin' && (
              <button
                onClick={() => handleNavClick('admin')}
                className="btn btn-secondary justify-start px-4 py-3"
              >
                <ShieldCheck size={18} className="text-brand-gold" /> Admin Console
              </button>
            )}

            {(!currentUser || currentUser.role === 'organizer' || currentUser.role === 'admin') && (
              <button
                onClick={handleListEventClick}
                className="btn btn-primary py-3.5 px-4 mt-1 justify-center"
              >
                <PlusCircle size={18} /> List Your Event Live
              </button>
            )}

            {currentUser ? (
              <div className="flex items-center justify-between px-4 py-3 bg-white/5 rounded-xl mt-2 border border-white/10">
                <div className="flex items-center gap-2.5 text-white font-semibold text-sm">
                  {showUserImage ? (
                    <img
                      src={userImgUrl}
                      alt={currentUser.fullName || currentUser.name || 'User Profile'}
                      onError={() => setImgError(true)}
                      className={`w-10 h-10 rounded-full object-cover border-2 shrink-0 ${roleAccentBorder}`}
                    />
                  ) : (
                    <div
                      className={`w-10 h-10 rounded-full bg-brand-deep border-2 flex items-center justify-center text-white font-extrabold text-base shrink-0 ${roleAccentBorder}`}
                    >
                      {getInitials(currentUser)}
                    </div>
                  )}
                  <div>
                    <div className="text-white font-bold">{currentUser?.name || currentUser?.fullName || 'User'}</div>
                    <div className={`text-xs capitalize ${currentUser.role === 'admin' ? 'text-brand-gold' : 'text-brand-primary-light'}`}>
                      {currentUser?.role === 'admin' ? 'Super Admin' : currentUser?.role}
                    </div>
                  </div>
                </div>
                <button
                  onClick={() => { onLogout(); setIsMobileMenuOpen(false); }}
                  className="bg-red-500/20 border border-red-500/40 text-red-400 px-3 py-1.5 rounded-lg cursor-pointer text-xs font-semibold flex items-center gap-1.5"
                >
                  <LogOut size={14} /> Sign Out
                </button>
              </div>
            ) : (
              <button
                onClick={() => { onOpenAuthModal && onOpenAuthModal(); setIsMobileMenuOpen(false); }}
                className="btn btn-primary py-3.5 px-4 mt-2 justify-center"
              >
                <LogIn size={18} /> Sign In to Account
              </button>
            )}
          </div>
        </div>
      )}
    </header>
  );
}
