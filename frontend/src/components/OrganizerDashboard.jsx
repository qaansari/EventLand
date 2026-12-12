import React, { useState, useEffect, useMemo, useCallback } from 'react';
import {
  Building2,
  Ticket,
  TrendingUp,
  Calendar,
  Users,
  Download,
  FileSpreadsheet,
  Search,
  RefreshCw,
  Eye
} from 'lucide-react';
import { useToast } from '../context/ToastContext';
import SearchableSelect from './SearchableSelect';
import { adminApi } from '../services/api';
import { downloadCsvFile, formatExportDate, triggerBlobDownload } from '../utils/exportUtils';

const isPaidConfirmedBooking = (b) => {
  const pay = String(b?.paymentStatus ?? '').trim().toLowerCase();
  const st = String(b?.status ?? '').trim().toLowerCase();
  return (pay === 'paid' || b?.paymentStatus === 1) && st === 'confirmed';
};

export default function OrganizerDashboard({ events = [], onSelectEvent, currentUser = null }) {
  const { showSuccess, showError } = useToast();
  const [activeTab, setActiveTab] = useState('my-events'); // 'my-events' | 'orders' | 'roster'

  // Scoped organizer events + paid & confirmed bookings fetched directly from backend
  const [fetchedEvents, setFetchedEvents] = useState([]);
  const [hasBackendEvents, setHasBackendEvents] = useState(false);
  const [bookings, setBookings] = useState([]);
  const [loadingData, setLoadingData] = useState(false);

  const fetchOrganizerData = useCallback(async () => {
    if (!currentUser || (currentUser.role !== 'organizer' && currentUser.role !== 'admin')) return;
    setLoadingData(true);
    try {
      const [eventsRes, bookingsRes] = await Promise.all([
        adminApi.events.getAll(1, 100).catch(() => null),
        adminApi.bookings.getAll(1, 100, null, null, { paidOnly: true }).catch(() => null)
      ]);

      const loadedEvents = eventsRes?.items || (Array.isArray(eventsRes) ? eventsRes : null);
      if (loadedEvents) {
        setFetchedEvents(loadedEvents);
        setHasBackendEvents(true);
      } else {
        setHasBackendEvents(false);
      }

      const loadedBookings = bookingsRes?.items || (Array.isArray(bookingsRes) ? bookingsRes : []);
      setBookings(loadedBookings.filter(isPaidConfirmedBooking));
    } catch (err) {
      console.warn('Could not load organizer portal data:', err);
      setHasBackendEvents(false);
      setBookings([]);
    } finally {
      setLoadingData(false);
    }
  }, [currentUser]);

  useEffect(() => {
    fetchOrganizerData();
  }, [fetchOrganizerData]);

  // Scoped organizer events: trust backend-scoped /api/admin/events directly when available,
  // and only fall back to client-side filtering of the public events prop if the backend call failed.
  const organizerEvents = useMemo(() => {
    if (!currentUser) return [];
    if (hasBackendEvents) return fetchedEvents;
    if (currentUser.role === 'admin') return events;

    const userEmail = (currentUser.email || '').toLowerCase().trim();
    const candidateNames = [
      currentUser.organizerName,
      currentUser.companyName,
      currentUser.fullName,
      currentUser.name
    ]
      .filter(Boolean)
      .map(n => n.toLowerCase().trim());
    const userOrgId = currentUser.organizerId ? Number(currentUser.organizerId) : null;

    return events.filter(ev => {
      const evOrgId = ev.organizerId ?? ev.organizer?.id ?? null;
      if (userOrgId && evOrgId && Number(evOrgId) === userOrgId) return true;
      if (ev.organizerEmail && userEmail && ev.organizerEmail.toLowerCase().trim() === userEmail) return true;
      const orgName = (
        ev.organizerName ||
        (typeof ev.organizer === 'object' ? ev.organizer?.name : ev.organizer) ||
        ''
      ).toLowerCase().trim();
      if (orgName && candidateNames.includes(orgName)) return true;
      if (ev.createdBy && userEmail && ev.createdBy.toLowerCase().trim() === userEmail) return true;
      return false;
    });
  }, [hasBackendEvents, fetchedEvents, events, currentUser]);

  // Cascading Filter Bar State
  const [selectedEventId, setSelectedEventId] = useState('All Events');
  const [selectedShowSlot, setSelectedShowSlot] = useState('All Shows');
  const [orderSearchQuery, setOrderSearchQuery] = useState('');

  const currentSelectedEvent = useMemo(() => {
    if (selectedEventId === 'All Events') return null;
    return organizerEvents.find(e => String(e.id) === String(selectedEventId) || e.title === selectedEventId);
  }, [selectedEventId, organizerEvents]);

  const availableShows = useMemo(() => {
    if (!currentSelectedEvent) return [];
    return currentSelectedEvent.shows || currentSelectedEvent.eventShows || [];
  }, [currentSelectedEvent]);

  const handleEventFilterChange = (newEv) => {
    setSelectedEventId(newEv);
    setSelectedShowSlot('All Shows');
  };

  // Scope bookings strictly to Paid & Confirmed tickets for organizer's events
  const organizerBookings = useMemo(() => {
    const paidBookings = bookings.filter(isPaidConfirmedBooking);
    if (!currentUser || currentUser.role === 'admin') return paidBookings;
    if (organizerEvents.length === 0) return paidBookings;
    const orgEventIds = new Set(organizerEvents.map(e => String(e.id)));
    const orgEventTitles = new Set(organizerEvents.map(e => (e.title || '').toLowerCase()));
    return paidBookings.filter(b =>
      orgEventIds.has(String(b.eventId)) ||
      orgEventTitles.has((b.eventTitle || '').toLowerCase())
    );
  }, [bookings, organizerEvents, currentUser]);

  // Per-event paid stats for My Events cards
  const statsByEventId = useMemo(() => {
    const map = new Map();
    for (const b of organizerBookings) {
      const key = String(b.eventId);
      const prev = map.get(key) || { orders: 0, tickets: 0, revenue: 0 };
      const sub = Number(b.subtotalAmount);
      const amount = sub > 0 ? sub : (Number(b.totalAmount) || 0);
      map.set(key, {
        orders: prev.orders + 1,
        tickets: prev.tickets + (Number(b.quantity) || 1),
        revenue: prev.revenue + amount
      });
    }
    return map;
  }, [organizerBookings]);

  // Filtered orders reactive to Event, Show Slot, and Search query
  const filteredOrders = useMemo(() => {
    return organizerBookings.filter(b => {
      if (selectedEventId !== 'All Events') {
        const matchEv = String(b.eventId) === String(selectedEventId) ||
          b.eventTitle === selectedEventId ||
          (currentSelectedEvent && (b.eventTitle === currentSelectedEvent.title || String(b.eventId) === String(currentSelectedEvent.id)));
        if (!matchEv) return false;
      }

      if (selectedShowSlot !== 'All Shows') {
        const matchShow = String(b.eventShowId) === String(selectedShowSlot) ||
          b.showTitle === selectedShowSlot ||
          (b.showTitle && selectedShowSlot.includes(b.showTitle));
        if (!matchShow) return false;
      }

      if (orderSearchQuery.trim()) {
        const q = orderSearchQuery.toLowerCase();
        const matchRef = (b.bookingRef || `EVL-${b.id}`).toLowerCase().includes(q);
        const matchName = (b.customerName || '').toLowerCase().includes(q);
        const matchEmail = (b.customerEmail || '').toLowerCase().includes(q);
        if (!matchRef && !matchName && !matchEmail) return false;
      }

      return true;
    });
  }, [organizerBookings, selectedEventId, selectedShowSlot, orderSearchQuery, currentSelectedEvent]);

  // Read-only KPI totals across Paid & Confirmed tickets only
  const totalOrdersPlaced = filteredOrders.length;
  const totalTicketsSold = filteredOrders.reduce((sum, b) => sum + (Number(b.quantity) || 1), 0);
  const grossTicketRevenue = filteredOrders.reduce((sum, b) => {
    const sub = Number(b.subtotalAmount);
    return sum + (sub > 0 ? sub : (Number(b.totalAmount) || 0));
  }, 0);
  const totalRevenue = filteredOrders.reduce((sum, b) => sum + (Number(b.totalAmount) || 0), 0);

  // Read-only Attendee Roster (Paid & Confirmed Tickets Only)
  const [rosterEventFilter, setRosterEventFilter] = useState('All Events');
  const [rosterSearch, setRosterSearch] = useState('');

  const rosterData = useMemo(() => {
    return organizerBookings.map(b => ({
      id: b.bookingRef || `EVL-${b.id}`,
      name: b.customerName || 'Anonymous Attendee',
      email: b.customerEmail || '—',
      phone: b.customerPhone || '—',
      event: b.eventTitle || '—',
      tier: b.ticketTierName || `${b.quantity}x Tickets`,
      seat: b.selectedSeats && b.selectedSeats.length > 0
        ? b.selectedSeats.map(s => s.seatLabel || `R${s.seatRow}C${s.seatCol}`).join(', ')
        : 'General Admission',
      status: b.isCheckedIn ? 'Checked-in' : 'Not Checked-in',
      checkedInAt: b.checkedInAt
        ? new Date(b.checkedInAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
        : '—'
    }));
  }, [organizerBookings]);

  const filteredRoster = rosterData.filter(item => {
    const matchesEvent = rosterEventFilter === 'All Events' || item.event === rosterEventFilter;
    const q = rosterSearch.toLowerCase();
    const matchesQuery = !q || item.name.toLowerCase().includes(q) || item.email.toLowerCase().includes(q) || item.id.toLowerCase().includes(q);
    return matchesEvent && matchesQuery;
  });

  // Export Paid & Confirmed Tickets (only callable when orders exist)
  const handleExportOrders = async (overrideEvent = null) => {
    const targetEvent = overrideEvent || currentSelectedEvent;
    const rowsToExport = overrideEvent
      ? organizerBookings.filter(b => String(b.eventId) === String(overrideEvent.id) || b.eventTitle === overrideEvent.title)
      : filteredOrders;

    if (rowsToExport.length === 0) {
      showError('Export Empty', 'No paid orders found for the selected filter.');
      return;
    }

    const cleanEvName = targetEvent
      ? (targetEvent.title || 'Event').replace(/[^a-zA-Z0-9]/g, '_')
      : 'All_Events';

    try {
      const blob = await adminApi.bookings.exportCsv({
        eventId: targetEvent?.id || null,
        search: overrideEvent ? null : (orderSearchQuery.trim() || null),
        paidOnly: true
      });
      triggerBlobDownload(blob, `Organizer_Paid_Tickets_${cleanEvName}_${Date.now()}.csv`);
      showSuccess('Paid Tickets Exported (CSV) 📥', 'Exported verified Paid & Confirmed tickets.');
    } catch {
      const headers = [
        'Booking Ref', 'Customer Name', 'Customer Email', 'Customer Phone',
        'Event Title', 'Show Slot', 'Ticket Tier', 'Seat Numbers',
        'Quantity', 'Ticket Subtotal (PKR)', 'Total Paid (PKR)',
        'Status', 'Payment Status', 'Payment Method', 'Booking Date'
      ];

      const rows = rowsToExport.map(b => [
        b.bookingRef || `EVL-${b.id}`,
        b.customerName || '',
        b.customerEmail || '',
        b.customerPhone || '',
        b.eventTitle || '',
        b.showTitle || b.showDate || '',
        b.tierName || b.ticketTierName || '',
        (b.selectedSeats && b.selectedSeats.length > 0
          ? b.selectedSeats.map(s => s.seatLabel).join('; ')
          : 'General Admission'),
        b.quantity || 1,
        Number(b.subtotalAmount) > 0 ? b.subtotalAmount : (b.totalAmount || 0),
        b.totalAmount || 0,
        b.status || '',
        b.paymentStatus || '',
        b.paymentMethod || '',
        formatExportDate(b.createdAt)
      ]);

      downloadCsvFile(`Organizer_Paid_Tickets_${cleanEvName}_${Date.now()}.csv`, headers, rows);
      showSuccess('Paid Tickets Exported (CSV) 📥', `Successfully exported ${rowsToExport.length} paid ticket order(s).`);
    }
  };

  const handleExportRosterCSV = () => {
    if (filteredRoster.length === 0) {
      showError('Export Empty', 'No paid attendees found for the selected filter.');
      return;
    }
    const headers = ['Ticket ID', 'Attendee Name', 'Email', 'Phone', 'Event', 'Tier', 'Seat', 'Check-In Status', 'Check-In Time'];
    const rows = filteredRoster.map(r => [r.id, r.name, r.email, r.phone, r.event, r.tier, r.seat, r.status, r.checkedInAt]);
    downloadCsvFile(`EventLand_Paid_Roster_${Date.now()}.csv`, headers, rows);
    showSuccess('Manifest Exported (CSV) 📥', `Exported ${filteredRoster.length} paid attendee(s).`);
  };

  return (
    <div className="container" style={{ padding: '2rem 1.5rem', minHeight: '80vh' }}>
      {/* Top Header (Read-Only Portal) */}
      <div style={{
        display: 'flex',
        justifyContent: 'space-between',
        alignItems: 'center',
        flexWrap: 'wrap',
        gap: '1rem',
        marginBottom: '2rem'
      }}>
        <div>
          <div style={{
            display: 'inline-flex',
            alignItems: 'center',
            gap: '0.4rem',
            backgroundColor: 'rgba(13, 148, 136, 0.15)',
            color: '#2dd4bf',
            border: '1px solid rgba(13, 148, 136, 0.35)',
            padding: '0.3rem 0.8rem',
            borderRadius: '9999px',
            fontSize: '0.75rem',
            fontWeight: 800,
            marginBottom: '0.5rem'
          }}>
            <Building2 size={14} /> ORGANIZER REPORTING PORTAL (READ-ONLY)
          </div>
          <h1 style={{
            fontFamily: 'var(--font-display)',
            fontSize: 'clamp(1.8rem, 4vw, 2.5rem)',
            fontWeight: 900,
            color: '#fff',
            letterSpacing: '-0.02em'
          }}>
            Organizer Dashboard
          </h1>
          <p style={{ color: '#94a3b8', fontSize: '0.92rem' }}>
            View your assigned events, verified paid ticket orders, ticket counts, and revenue summaries.
          </p>
        </div>

        <button
          onClick={fetchOrganizerData}
          disabled={loadingData}
          className="btn btn-secondary"
          style={{ padding: '0.65rem 1.15rem', display: 'inline-flex', alignItems: 'center', gap: '0.45rem' }}
        >
          <RefreshCw size={16} className={loadingData ? 'animate-spin' : ''} />
          {loadingData ? 'Refreshing...' : 'Refresh Data'}
        </button>
      </div>

      {/* --- CASCADING EVENT & SHOW FILTER BAR --- */}
      <div style={{
        backgroundColor: 'rgba(15, 23, 42, 0.65)',
        border: '1px solid rgba(13, 148, 136, 0.25)',
        borderRadius: '16px',
        padding: '1.25rem',
        marginBottom: '1.75rem',
        display: 'grid',
        gridTemplateColumns: 'repeat(auto-fit, minmax(200px, 1fr))',
        gap: '1rem',
        alignItems: 'end',
        backdropFilter: 'blur(16px)'
      }}>
        <div>
          <label style={{ display: 'block', fontSize: '0.75rem', color: '#94a3b8', marginBottom: '0.35rem', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
            Filter by Event
          </label>
          <SearchableSelect
            value={selectedEventId}
            onChange={(e) => handleEventFilterChange(e.target.value)}
            options={['All Events', ...organizerEvents.map(e => e.title || `Event #${e.id}`)]}
            placeholder="All Events (Default)"
          />
        </div>

        <div>
          <label style={{ display: 'block', fontSize: '0.75rem', color: '#94a3b8', marginBottom: '0.35rem', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
            Filter by Show Slot {currentSelectedEvent ? `(${availableShows.length})` : ''}
          </label>
          <SearchableSelect
            value={selectedShowSlot}
            onChange={(e) => setSelectedShowSlot(e.target.value)}
            options={['All Shows', ...availableShows.map(s => s.showTitle || `${s.showDate || 'Slot'} at ${s.showTime || '7:00 PM'}`)]}
            placeholder="All Shows (Default)"
            disabled={selectedEventId === 'All Events' || availableShows.length === 0}
          />
        </div>

        <div>
          <label style={{ display: 'block', fontSize: '0.75rem', color: '#94a3b8', marginBottom: '0.35rem', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
            Search Paid Orders
          </label>
          <div style={{ position: 'relative' }}>
            <Search size={15} color="#94a3b8" style={{ position: 'absolute', left: '0.75rem', top: '50%', transform: 'translateY(-50%)' }} />
            <input
              type="text"
              placeholder="Ref #, Name, or Email..."
              value={orderSearchQuery}
              onChange={(e) => setOrderSearchQuery(e.target.value)}
              style={{
                width: '100%',
                padding: '0.55rem 0.75rem 0.55rem 2.2rem',
                backgroundColor: '#1e293b',
                border: '1px solid rgba(255, 255, 255, 0.1)',
                borderRadius: '8px',
                color: '#fff',
                fontSize: '0.85rem',
                outline: 'none'
              }}
            />
          </div>
        </div>

        {/* Export button visible ONLY when paid orders exist */}
        {filteredOrders.length > 0 && (
          <div>
            <button
              onClick={() => handleExportOrders()}
              className="btn btn-primary"
              style={{ width: '100%', fontSize: '0.84rem', padding: '0.58rem 0.85rem', borderRadius: '8px', display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '0.4rem' }}
              title="Export verified paid tickets to Excel-safe CSV"
            >
              <Download size={14} /> Export Paid CSV / Excel
            </button>
          </div>
        )}
      </div>

      {/* --- DYNAMIC LIVE KPI CARDS GRID --- */}
      <div style={{
        display: 'grid',
        gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))',
        gap: '1.25rem',
        marginBottom: '2rem'
      }}>
        <div className="glass-card" style={{ padding: '1.4rem', borderLeft: '4px solid #3b82f6' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '0.75rem' }}>
            <span style={{ fontSize: '0.75rem', color: '#94a3b8', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
              PAID ORDERS
            </span>
            <div style={{ backgroundColor: 'rgba(59, 130, 246, 0.2)', padding: '0.4rem', borderRadius: '8px' }}>
              <FileSpreadsheet size={18} color="#60a5fa" />
            </div>
          </div>
          <h2 style={{ fontFamily: 'var(--font-display)', fontSize: '1.85rem', fontWeight: 900, color: '#fff' }}>
            {totalOrdersPlaced.toLocaleString()}
          </h2>
          <span style={{ fontSize: '0.78rem', color: '#60a5fa', fontWeight: 600 }}>
            {selectedEventId === 'All Events' ? 'Across all assigned events' : selectedEventId}
          </span>
        </div>

        <div className="glass-card" style={{ padding: '1.4rem', borderLeft: '4px solid #a855f7' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '0.75rem' }}>
            <span style={{ fontSize: '0.75rem', color: '#94a3b8', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
              TICKETS SOLD
            </span>
            <div style={{ backgroundColor: 'rgba(168, 85, 247, 0.2)', padding: '0.4rem', borderRadius: '8px' }}>
              <Ticket size={18} color="#c084fc" />
            </div>
          </div>
          <h2 style={{ fontFamily: 'var(--font-display)', fontSize: '1.85rem', fontWeight: 900, color: '#fff' }}>
            {totalTicketsSold.toLocaleString()}
          </h2>
          <span style={{ fontSize: '0.78rem', color: '#c084fc', fontWeight: 600 }}>
            {selectedShowSlot === 'All Shows' ? 'Paid & confirmed passes' : selectedShowSlot}
          </span>
        </div>

        <div className="glass-card" style={{ padding: '1.4rem', borderLeft: '4px solid #10b981' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '0.75rem' }}>
            <span style={{ fontSize: '0.75rem', color: '#94a3b8', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
              TICKET REVENUE
            </span>
            <div style={{ backgroundColor: 'rgba(16, 185, 129, 0.2)', padding: '0.4rem', borderRadius: '8px' }}>
              <TrendingUp size={18} color="#34d399" />
            </div>
          </div>
          <h2 style={{ fontFamily: 'var(--font-display)', fontSize: '1.85rem', fontWeight: 900, color: '#34d399' }}>
            PKR {grossTicketRevenue.toLocaleString()}
          </h2>
          <span style={{ fontSize: '0.78rem', color: '#2dd4bf', fontWeight: 600 }}>
            {filteredOrders.length > 0
              ? `Gross Tickets • PKR ${totalRevenue.toLocaleString()} incl. fees`
              : 'Paid & confirmed tickets only'}
          </span>
        </div>

        <div className="glass-card" style={{ padding: '1.4rem', borderLeft: '4px solid #f59e0b' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '0.75rem' }}>
            <span style={{ fontSize: '0.75rem', color: '#94a3b8', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.05em' }}>
              ASSIGNED EVENTS
            </span>
            <div style={{ backgroundColor: 'rgba(245, 158, 11, 0.2)', padding: '0.4rem', borderRadius: '8px' }}>
              <Building2 size={18} color="#fbbf24" />
            </div>
          </div>
          <h2 style={{ fontFamily: 'var(--font-display)', fontSize: '1.85rem', fontWeight: 900, color: '#fbbf24' }}>
            {organizerEvents.length} {organizerEvents.length === 1 ? 'Event' : 'Events'}
          </h2>
          <span style={{ fontSize: '0.78rem', color: '#94a3b8' }}>
            {currentUser?.organizerName || currentUser?.companyName || currentUser?.fullName || currentUser?.name || 'Organizer Account'}
          </span>
        </div>
      </div>

      {/* Read-Only Navigation Tabs */}
      <div style={{ display: 'flex', gap: '0.5rem', marginBottom: '1.75rem', borderBottom: '1px solid rgba(255,255,255,0.08)', paddingBottom: '0.75rem', flexWrap: 'wrap' }}>
        <button
          onClick={() => setActiveTab('my-events')}
          className={`btn ${activeTab === 'my-events' ? 'btn-primary' : 'btn-secondary'}`}
          style={{ padding: '0.6rem 1.2rem', fontSize: '0.88rem' }}
        >
          <Ticket size={16} /> My Events ({organizerEvents.length})
        </button>
        <button
          onClick={() => setActiveTab('orders')}
          className={`btn ${activeTab === 'orders' ? 'btn-primary' : 'btn-secondary'}`}
          style={{ padding: '0.6rem 1.2rem', fontSize: '0.88rem' }}
        >
          <FileSpreadsheet size={16} /> Paid Orders ({filteredOrders.length})
        </button>
        <button
          onClick={() => setActiveTab('roster')}
          className={`btn ${activeTab === 'roster' ? 'btn-primary' : 'btn-secondary'}`}
          style={{ padding: '0.6rem 1.2rem', fontSize: '0.88rem' }}
        >
          <Users size={16} /> Attendee List ({filteredRoster.length})
        </button>
      </div>

      {/* --- TAB 1: MY EVENTS (READ-ONLY) --- */}
      {activeTab === 'my-events' && (
        organizerEvents.length === 0 ? (
          <div className="glass-card" style={{ padding: '3rem', textAlign: 'center', color: '#94a3b8' }}>
            <Ticket size={40} color="#0d9488" style={{ margin: '0 auto 0.75rem', opacity: 0.6 }} />
            <div style={{ fontWeight: 700, color: '#fff', fontSize: '1.05rem', marginBottom: '0.35rem' }}>
              No Events Assigned
            </div>
            <div>No events are currently linked to your organizer account.</div>
          </div>
        ) : (
          <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(320px, 1fr))', gap: '1.5rem' }}>
            {organizerEvents.map((ev) => {
              const evStats = statsByEventId.get(String(ev.id)) || { orders: 0, tickets: 0, revenue: 0 };
              const dateLabel = ev.startDateUtc
                ? new Date(ev.startDateUtc).toLocaleDateString('en-US', { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' })
                : (ev.date || 'Scheduled');

              return (
                <div key={ev.id} className="glass-card" style={{ padding: '1.5rem', display: 'flex', flexDirection: 'column', justifyContent: 'space-between' }}>
                  <div>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '0.85rem' }}>
                      <span className={`badge ${ev.status === 'Live' || ev.status === 'LIVE' ? 'badge-live' : 'badge-fast'}`}>
                        {ev.status || 'Active'}
                      </span>
                      <span style={{ fontSize: '0.75rem', color: '#94a3b8', fontWeight: 600 }}>
                        {ev.cityName || ev.city || 'Pakistan'}
                      </span>
                    </div>

                    <h3 style={{ fontFamily: 'var(--font-display)', fontSize: '1.25rem', fontWeight: 800, color: '#fff', marginBottom: '0.4rem' }}>
                      {ev.title}
                    </h3>
                    <div style={{ fontSize: '0.85rem', color: '#94a3b8', marginBottom: '1rem' }}>
                      <Calendar size={14} color="#0d9488" style={{ display: 'inline', marginRight: '4px' }} />
                      {dateLabel}
                    </div>

                    <div style={{ backgroundColor: 'rgba(0,0,0,0.3)', padding: '0.9rem', borderRadius: '10px', marginBottom: '1.25rem', display: 'grid', gridTemplateColumns: 'repeat(3, 1fr)', gap: '0.5rem', textAlign: 'center' }}>
                      <div>
                        <div style={{ fontSize: '0.7rem', color: '#94a3b8', textTransform: 'uppercase' }}>Orders</div>
                        <div style={{ fontSize: '1rem', fontWeight: 800, color: '#60a5fa' }}>{evStats.orders}</div>
                      </div>
                      <div>
                        <div style={{ fontSize: '0.7rem', color: '#94a3b8', textTransform: 'uppercase' }}>Tickets</div>
                        <div style={{ fontSize: '1rem', fontWeight: 800, color: '#c084fc' }}>{evStats.tickets}</div>
                      </div>
                      <div>
                        <div style={{ fontSize: '0.7rem', color: '#94a3b8', textTransform: 'uppercase' }}>Revenue</div>
                        <div style={{ fontSize: '1rem', fontWeight: 800, color: '#34d399' }}>PKR {evStats.revenue.toLocaleString()}</div>
                      </div>
                    </div>
                  </div>

                  <div style={{ display: 'flex', gap: '0.5rem' }}>
                    <button
                      onClick={() => {
                        handleEventFilterChange(ev.title || String(ev.id));
                        setActiveTab('orders');
                      }}
                      className="btn btn-secondary"
                      style={{ flex: 1, fontSize: '0.82rem', padding: '0.5rem', display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '0.35rem' }}
                    >
                      <Eye size={14} /> View Orders
                    </button>
                    {onSelectEvent && (
                      <button
                        onClick={() => onSelectEvent(ev)}
                        className="btn btn-secondary"
                        style={{ flex: 1, fontSize: '0.82rem', padding: '0.5rem' }}
                      >
                        Event Page
                      </button>
                    )}
                    {evStats.orders > 0 && (
                      <button
                        onClick={() => handleExportOrders(ev)}
                        className="btn btn-primary"
                        style={{ fontSize: '0.82rem', padding: '0.5rem 0.75rem' }}
                        title="Export paid orders for this event"
                      >
                        <Download size={14} />
                      </button>
                    )}
                  </div>
                </div>
              );
            })}
          </div>
        )
      )}

      {/* --- TAB 2: PAID ORDERS LOG (READ-ONLY) --- */}
      {activeTab === 'orders' && (
        <div className="glass-card" style={{ padding: '1.75rem', borderRadius: '16px' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '1.5rem', flexWrap: 'wrap', gap: '1rem' }}>
            <div>
              <h3 style={{ fontSize: '1.25rem', fontWeight: 800, color: '#fff', marginBottom: '0.2rem', display: 'flex', alignItems: 'center', gap: '0.5rem' }}>
                <FileSpreadsheet size={20} color="#0d9488" /> Verified Paid Orders & Tickets
              </h3>
              <p style={{ fontSize: '0.85rem', color: '#94a3b8' }}>
                Showing {filteredOrders.length} paid order(s) for {selectedEventId} {selectedShowSlot !== 'All Shows' ? `• ${selectedShowSlot}` : ''}.
              </p>
            </div>

            {filteredOrders.length > 0 && (
              <button onClick={() => handleExportOrders()} className="btn btn-primary" style={{ fontSize: '0.82rem', padding: '0.55rem 0.9rem' }}>
                <Download size={14} /> Export Paid CSV / Excel
              </button>
            )}
          </div>

          <div className="mature-table-wrapper">
            <table className="mature-data-table">
              <thead>
                <tr style={{ background: 'rgba(255, 255, 255, 0.04)', borderBottom: '1px solid rgba(255, 255, 255, 0.08)' }}>
                  <th style={{ padding: '1rem', color: '#94a3b8' }}>Order Ref</th>
                  <th style={{ padding: '1rem', color: '#94a3b8' }}>Customer</th>
                  <th style={{ padding: '1rem', color: '#94a3b8' }}>Event & Show Slot</th>
                  <th style={{ padding: '1rem', color: '#94a3b8' }}>Seats / Quantity</th>
                  <th style={{ padding: '1rem', color: '#94a3b8' }}>Ticket Revenue</th>
                  <th style={{ padding: '1rem', color: '#94a3b8' }}>Status</th>
                </tr>
              </thead>
              <tbody>
                {filteredOrders.length === 0 ? (
                  <tr>
                    <td colSpan={6} style={{ padding: '3rem', textAlign: 'center', color: '#94a3b8' }}>
                      <Ticket size={36} color="#0d9488" style={{ margin: '0 auto 0.75rem', opacity: 0.5 }} />
                      <div style={{ fontWeight: 700, color: '#fff', fontSize: '1rem', marginBottom: '0.35rem' }}>No Paid Orders Found</div>
                      <div>No verified paid orders match the current Event and Show slot filter.</div>
                    </td>
                  </tr>
                ) : (
                  filteredOrders.map(b => {
                    const ticketRevenue = Number(b.subtotalAmount) > 0 ? Number(b.subtotalAmount) : (Number(b.totalAmount) || 0);
                    return (
                      <tr key={b.id || b.bookingRef} style={{ borderBottom: '1px solid rgba(255, 255, 255, 0.05)' }}>
                        <td style={{ padding: '1rem', fontWeight: 800, color: '#2dd4bf' }}>
                          {b.bookingRef || `EVL-${b.id}`}
                        </td>
                        <td style={{ padding: '1rem' }}>
                          <div style={{ fontWeight: 700, color: '#fff' }}>{b.customerName || 'Anonymous Customer'}</div>
                          <div style={{ fontSize: '0.75rem', color: '#94a3b8' }}>{b.customerEmail} {b.customerPhone ? `• ${b.customerPhone}` : ''}</div>
                        </td>
                        <td style={{ padding: '1rem' }}>
                          <div style={{ color: '#f8fafc', fontWeight: 600 }}>{b.eventTitle}</div>
                          <div style={{ fontSize: '0.75rem', color: '#2dd4bf' }}>{b.showTitle || b.showDate || 'Main Show Slot'}</div>
                        </td>
                        <td style={{ padding: '1rem' }}>
                          <div style={{ color: '#fbbf24', fontWeight: 700 }}>{b.ticketTierName || b.tierName || 'Standard Entry'}</div>
                          <div style={{ fontSize: '0.75rem', color: '#94a3b8' }}>
                            {b.selectedSeats && b.selectedSeats.length > 0
                              ? b.selectedSeats.map(s => s.seatLabel).join(', ')
                              : `${b.quantity || 1} Pass(es)`}
                          </div>
                        </td>
                        <td style={{ padding: '1rem', fontWeight: 800, color: '#34d399' }}>
                          PKR {ticketRevenue.toLocaleString()}
                        </td>
                        <td style={{ padding: '1rem' }}>
                          <span style={{
                            padding: '0.25rem 0.65rem',
                            borderRadius: '9999px',
                            fontSize: '0.72rem',
                            fontWeight: 800,
                            backgroundColor: 'rgba(52, 211, 153, 0.18)',
                            color: '#34d399'
                          }}>
                            Paid & Confirmed ✓
                          </span>
                        </td>
                      </tr>
                    );
                  })
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {/* --- TAB 3: ATTENDEE LIST (READ-ONLY) --- */}
      {activeTab === 'roster' && (
        <div className="glass-card" style={{ padding: '1.75rem' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '1.5rem', flexWrap: 'wrap', gap: '1rem' }}>
            <div>
              <h3 style={{ fontSize: '1.25rem', fontWeight: 800, color: '#fff', marginBottom: '0.2rem' }}>
                Paid Attendee Directory
              </h3>
              <p style={{ fontSize: '0.85rem', color: '#94a3b8' }}>
                Verified paid ticket holders ({filteredRoster.length} record{filteredRoster.length === 1 ? '' : 's'}).
              </p>
            </div>

            {filteredRoster.length > 0 && (
              <button onClick={handleExportRosterCSV} className="btn btn-primary" style={{ fontSize: '0.88rem' }}>
                <Download size={16} /> Export CSV Manifest
              </button>
            )}
          </div>

          <div style={{ display: 'flex', gap: '1rem', marginBottom: '1.25rem', flexWrap: 'wrap' }}>
            <div style={{ position: 'relative', flexGrow: 1, maxWidth: '400px' }}>
              <Search size={16} color="#94a3b8" style={{ position: 'absolute', left: '12px', top: '50%', transform: 'translateY(-50%)' }} />
              <input
                type="text"
                placeholder="Search by Name, Email, or Ticket ID..."
                value={rosterSearch}
                onChange={(e) => setRosterSearch(e.target.value)}
                style={{ width: '100%', backgroundColor: '#16233f', color: '#fff', border: '1px solid rgba(13, 148, 136, 0.3)', borderRadius: '8px', padding: '0.6rem 0.8rem 0.6rem 2.2rem', fontSize: '0.88rem', outline: 'none' }}
              />
            </div>

            <select
              value={rosterEventFilter}
              onChange={(e) => setRosterEventFilter(e.target.value)}
              style={{ backgroundColor: '#16233f', color: '#fff', border: '1px solid rgba(13, 148, 136, 0.3)', borderRadius: '8px', padding: '0.6rem 1rem', fontSize: '0.88rem', outline: 'none' }}
            >
              <option value="All Events">All Events</option>
              {organizerEvents.map(ev => (
                <option key={ev.id} value={ev.title}>{ev.title}</option>
              ))}
            </select>
          </div>

          <div className="mature-table-wrapper">
            <table className="mature-data-table">
              <thead>
                <tr>
                  <th>TICKET ID</th>
                  <th>ATTENDEE NAME</th>
                  <th>EVENT</th>
                  <th>PASS TIER / SEAT</th>
                  <th>CHECK-IN STATUS</th>
                  <th>CHECK-IN TIME</th>
                </tr>
              </thead>
              <tbody>
                {filteredRoster.length === 0 ? (
                  <tr>
                    <td colSpan={6} style={{ padding: '2.5rem', textAlign: 'center', color: '#94a3b8' }}>
                      No paid attendees found for the selected filter.
                    </td>
                  </tr>
                ) : (
                  filteredRoster.map((row) => (
                    <tr key={row.id}>
                      <td style={{ fontWeight: 800, color: '#2dd4bf' }}>{row.id}</td>
                      <td>
                        <div style={{ fontWeight: 700, color: '#fff' }}>{row.name}</div>
                        <div style={{ fontSize: '0.75rem', color: '#94a3b8' }}>{row.email} • {row.phone}</div>
                      </td>
                      <td style={{ color: '#e2e8f0' }}>{row.event}</td>
                      <td>
                        <div style={{ color: '#fbbf24', fontWeight: 700 }}>{row.tier}</div>
                        <div style={{ fontSize: '0.75rem', color: '#94a3b8' }}>{row.seat}</div>
                      </td>
                      <td>
                        <span style={{
                          padding: '0.25rem 0.6rem',
                          borderRadius: '9999px',
                          fontSize: '0.72rem',
                          fontWeight: 800,
                          backgroundColor: row.status === 'Checked-in' ? 'rgba(52, 211, 153, 0.18)' : 'rgba(245, 158, 11, 0.18)',
                          color: row.status === 'Checked-in' ? '#34d399' : '#fbbf24'
                        }}>
                          {row.status}
                        </span>
                      </td>
                      <td style={{ color: '#94a3b8' }}>{row.checkedInAt}</td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}
