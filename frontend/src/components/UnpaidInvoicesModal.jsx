import React, { useState, useReducer, useEffect, useCallback } from 'react';
import {
  X,
  Clock,
  CheckCircle,
  Trash2,
  Search,
  AlertCircle,
  RefreshCw,
  FileText,
  Zap,
  ExternalLink,
  ShieldCheck
} from 'lucide-react';
import { bookingsApi, paymentsApi } from '../services/api';
import { useToast } from '../context/ToastContext';
import { useConfirm } from '../context/ConfirmContext';
import {
  unpaidInvoicesReducer,
  initialUnpaidInvoicesState
} from '../machines/unpaidInvoicesReducer';

export default function UnpaidInvoicesModal({ currentUser, onClose, onPaymentSuccess, onInvoicePaid }) {
  const { showSuccess, showError, showWarning } = useToast();
  const confirm = useConfirm();
  const [invoices, setInvoices] = useState([]);
  const [modalState, dispatchModal] = useReducer(unpaidInvoicesReducer, initialUnpaidInvoicesState);
  const loading = modalState.listStatus === 'loading';
  const activePayKey = modalState.activeAction?.type === 'paypro' ? modalState.activeAction.invoiceKey : null;
  const activeVerifyKey = modalState.activeAction?.type === 'verify' ? modalState.activeAction.invoiceKey : null;
  const [searchQuery, setSearchQuery] = useState('');
  const [nowMs, setNowMs] = useState(() => Date.now());

  const loadUnpaidInvoices = useCallback(async () => {
    if (!currentUser?.email) {
      setInvoices([]);
      dispatchModal({ type: 'LOAD_SUCCESS' });
      return;
    }

    dispatchModal({ type: 'LOAD_START' });
    const userEmail = currentUser.email.toLowerCase();
    const storageKey = `eventland_unpaid_invoices_${userEmail}`;

    try {
      let localInvoices = [];
      const userLocalRaw = localStorage.getItem(storageKey);
      if (userLocalRaw) {
        try {
          localInvoices = JSON.parse(userLocalRaw).filter(
            (inv) => (inv.customerEmail || '').toLowerCase() === userEmail
          );
        } catch {
          // ignore malformed local cache
        }
      }

      let apiInvoices = [];
      try {
        const bksRes = await bookingsApi.getBookingsByEmail(currentUser.email, 1, 50);
        const bksList = Array.isArray(bksRes) ? bksRes : (bksRes?.items || []);

        apiInvoices = bksList
          .filter((b) => b.paymentStatus !== 'Paid' && b.status !== 'Confirmed' && b.status !== 'Cancelled')
          .filter((b) => (b.customerEmail || '').toLowerCase() === userEmail)
          .map((b) => {
            const baseAmt = b.totalAmount || (b.unitPrice || 1500) * (b.quantity || 1);
            return {
              id: b.id,
              bookingId: b.id,
              bookingRef: b.bookingRef || `EVL-${b.id}`,
              voucherCode: b.providerTransactionId || b.voucherCode || null,
              customerName: b.customerName,
              customerEmail: b.customerEmail,
              customerPhone: b.customerPhone,
              eventTitle: b.eventTitle || 'Live Event',
              venueName: b.venueName || 'EventLand Partner Venue',
              date: b.showDate || 'Upcoming Show',
              time: b.showTime || 'Scheduled Slot',
              totalAmount: baseAmt,
              quantity: b.quantity || 1,
              paymentStatus: b.paymentStatus || 'Pending',
              createdAt: b.createdAt || new Date().toISOString(),
              expiresAt: b.paymentExpiresAt || new Date(Date.now() + 1800000).toISOString()
            };
          });
      } catch (e) {
        console.warn('Could not fetch API bookings for unpaid invoices:', e);
      }

      // Prefer live API records over local cache when both exist
      const mergedMap = new Map();
      apiInvoices.forEach((inv) => {
        const key = inv.bookingRef || String(inv.bookingId || inv.id);
        mergedMap.set(key, inv);
      });
      localInvoices.forEach((inv) => {
        if ((inv.customerEmail || '').toLowerCase() !== userEmail) return;
        const key = inv.bookingRef || String(inv.bookingId || inv.id);
        if (!mergedMap.has(key)) {
          mergedMap.set(key, inv);
        }
      });

      const finalInvoices = Array.from(mergedMap.values());
      setInvoices(finalInvoices);
      localStorage.setItem(storageKey, JSON.stringify(finalInvoices));
      dispatchModal({ type: 'LOAD_SUCCESS' });
    } catch (err) {
      console.error('Error loading unpaid invoices:', err);
      dispatchModal({ type: 'LOAD_ERROR', message: err.message || 'Failed to load unpaid invoices.' });
      showError('Error', 'Failed to load unpaid invoices.');
    }
  }, [currentUser, showError]);

  useEffect(() => {
    loadUnpaidInvoices();
  }, [loadUnpaidInvoices]);

  // Drift-free 1s clock for hold countdowns
  useEffect(() => {
    const interval = setInterval(() => setNowMs(Date.now()), 1000);
    return () => clearInterval(interval);
  }, []);

  const getRemainingSeconds = (expiresAt) => {
    if (!expiresAt) return 0;
    const expMs = new Date(expiresAt).getTime();
    if (Number.isNaN(expMs)) return 0;
    return Math.max(0, Math.floor((expMs - nowMs) / 1000));
  };

  const formatTimer = (secs) => {
    if (!secs || secs <= 0) return 'Expired';
    const m = Math.floor(secs / 60);
    const s = secs % 60;
    return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
  };

  const handlePayWithPayPro = async (invoice) => {
    const refKey = invoice.bookingRef || String(invoice.bookingId || invoice.id);
    if (getRemainingSeconds(invoice.expiresAt) <= 0) {
      showError('Hold Expired', 'This reservation hold has expired. Please create a new booking.');
      return;
    }

    dispatchModal({ type: 'ACTION_START', action: { type: 'paypro', invoiceKey: refKey } });
    try {
      const returnUrl = `${window.location.origin}/payments/return`;
      const res = await paymentsApi.createPayment(invoice.bookingRef, 'paypro', returnUrl);
      const paymentUrl = res?.paymentUrl || res?.click2PayUrl || res?.connectUrl;

      if (res?.isPaid || String(res?.status || '').toLowerCase() === 'paid') {
        showSuccess('Already Paid! 🎉', 'Your payment is already confirmed. Refreshing your tickets...');
        onInvoicePaid?.(invoice);
        onPaymentSuccess?.(invoice);
        await loadUnpaidInvoices();
        return;
      }

      if (!paymentUrl) {
        throw new Error(res?.message || 'PayPro Marketplace URL was not returned. Please try again.');
      }

      try {
        localStorage.setItem('last_order_number', res?.voucherCode || invoice.bookingRef);
        localStorage.setItem('last_booking_ref', invoice.bookingRef);
        localStorage.setItem('last_event_title', invoice.eventTitle || '');
      } catch {
        // ignore storage errors
      }

      showSuccess('Redirecting to PayPro 💳', 'Taking you to PayPro Marketplace to complete your payment...');
      window.location.assign(paymentUrl);
    } catch (err) {
      showError('PayPro Error', err.message || 'Unable to launch PayPro checkout.');
    } finally {
      dispatchModal({ type: 'ACTION_DONE' });
    }
  };

  const handleVerifyPayProStatus = async (invoice) => {
    const refKey = invoice.bookingRef || String(invoice.bookingId || invoice.id);
    dispatchModal({ type: 'ACTION_START', action: { type: 'verify', invoiceKey: refKey } });
    try {
      const res = await paymentsApi.getPaymentStatus(invoice.bookingRef);
      if (res?.isPaid || String(res?.paymentStatus || '').toLowerCase() === 'paid') {
        showSuccess('Payment Confirmed! 🎉', `Booking #${invoice.bookingRef} is verified and your E-Ticket is ready.`);
        onInvoicePaid?.(invoice);
        onPaymentSuccess?.(invoice);
        await loadUnpaidInvoices();
      } else if (res?.isExpired) {
        showWarning('Reservation Expired', 'The payment hold window has elapsed.');
        await loadUnpaidInvoices();
      } else {
        showWarning('Payment Pending ⏳', 'PayPro has not confirmed payment for this invoice yet.');
      }
    } catch (err) {
      showError('Verification Failed', err.message || 'Could not check PayPro status.');
    } finally {
      dispatchModal({ type: 'ACTION_DONE' });
    }
  };

  const handleCancelInvoice = async (refKey) => {
    const isConfirmed = await confirm({
      title: 'Cancel Unpaid Invoice',
      message: `Are you sure you want to cancel unpaid invoice #${refKey}?`,
      description: 'This will release your seat reservation so others may book these seats.',
      confirmText: 'Cancel Reservation',
      cancelText: 'Keep Reservation',
      variant: 'danger'
    });
    if (!isConfirmed) return;

    const updatedList = invoices.filter((inv) => (inv.bookingRef || String(inv.bookingId || inv.id)) !== refKey);
    setInvoices(updatedList);

    if (currentUser?.email) {
      const userEmail = currentUser.email.toLowerCase();
      localStorage.setItem(`eventland_unpaid_invoices_${userEmail}`, JSON.stringify(updatedList));
    }

    showSuccess('Invoice Removed', `Unpaid invoice #${refKey} has been removed.`);
  };

  const filteredInvoices = invoices.filter((inv) => {
    if (!searchQuery) return true;
    const q = searchQuery.toLowerCase();
    return (
      inv.bookingRef?.toLowerCase().includes(q) ||
      inv.eventTitle?.toLowerCase().includes(q) ||
      inv.customerName?.toLowerCase().includes(q) ||
      inv.voucherCode?.toLowerCase().includes(q)
    );
  });

  const totalOutstanding = filteredInvoices.reduce((sum, i) => sum + (i.totalAmount || 0), 0);

  if (!currentUser) {
    return (
      <div style={{
        position: 'fixed',
        inset: 0,
        backgroundColor: 'rgba(3, 7, 18, 0.85)',
        backdropFilter: 'blur(12px)',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        zIndex: 9999,
        padding: '1.5rem'
      }}>
        <div className="card" style={{ maxWidth: '420px', width: '100%', textAlign: 'center', padding: '2rem' }}>
          <AlertCircle size={44} color="#fbbf24" style={{ margin: '0 auto 1rem' }} />
          <h3 style={{ color: '#fff', fontSize: '1.25rem', fontWeight: 800, marginBottom: '0.5rem' }}>Authentication Required</h3>
          <p style={{ color: '#94a3b8', fontSize: '0.9rem', marginBottom: '1.5rem' }}>
            Please sign in to view and complete your unpaid PayPro invoices.
          </p>
          <button onClick={onClose} className="btn btn-primary" style={{ width: '100%', justifyContent: 'center' }}>
            Close
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="modal-overlay">
      <div className="modal-content glass-panel animate-scale-up" style={{
        width: '100%',
        maxWidth: '780px',
        maxHeight: '90vh',
        borderRadius: '24px',
        border: '1px solid rgba(13, 148, 136, 0.35)',
        boxShadow: '0 12px 36px rgba(0, 0, 0, 0.5)',
        display: 'flex',
        flexDirection: 'column',
        overflow: 'hidden'
      }}>
        {/* Header */}
        <div style={{
          padding: 'clamp(1rem, 2.5vw, 1.5rem)',
          borderBottom: '1px solid rgba(255, 255, 255, 0.08)',
          display: 'flex',
          justifyContent: 'space-between',
          alignItems: 'center',
          backgroundColor: 'var(--bg-card-solid)'
        }}>
          <div>
            <div style={{ display: 'flex', alignItems: 'center', gap: '0.5rem' }}>
              <span className="badge" style={{ backgroundColor: 'rgba(13, 148, 136, 0.2)', color: '#2dd4bf', fontWeight: 800, fontSize: '0.75rem', display: 'inline-flex', alignItems: 'center', gap: '0.3rem' }}>
                <Zap size={12} /> PAYPRO ONLINE GATEWAY
              </span>
              <span style={{ fontSize: '0.75rem', color: '#94a3b8' }}>
                30-Min Seat Reservation Holds
              </span>
            </div>
            <h2 style={{ fontSize: '1.25rem', fontWeight: 800, color: '#fff', margin: '0.2rem 0 0 0', display: 'flex', alignItems: 'center', gap: '0.5rem' }}>
              <FileText size={22} color="#0d9488" /> Unpaid &amp; Pending Invoices ({invoices.length})
            </h2>
          </div>
          <button
            onClick={onClose}
            aria-label="Close modal"
            style={{
              background: 'rgba(255, 255, 255, 0.05)',
              border: 'none',
              borderRadius: '50%',
              width: '36px',
              height: '36px',
              color: '#94a3b8',
              cursor: 'pointer',
              display: 'flex',
              alignItems: 'center',
              justifyContent: 'center',
              flexShrink: 0
            }}
          >
            <X size={18} />
          </button>
        </div>

        {/* PayPro Gateway Info Strip */}
        <div style={{
          padding: '0.75rem 1.5rem',
          background: 'rgba(13, 148, 136, 0.1)',
          borderBottom: '1px solid rgba(13, 148, 136, 0.25)',
          display: 'flex',
          alignItems: 'center',
          gap: '0.5rem',
          fontSize: '0.8rem',
          color: '#cbd5e1'
        }}>
          <ShieldCheck size={16} color="#2dd4bf" style={{ flexShrink: 0 }} />
          <span>Complete your unpaid reservations directly via <strong>PayPro Marketplace</strong> (Card, 1Link, EasyPaisa, JazzCash).</span>
        </div>

        {/* Search & Refresh Bar */}
        <div style={{ padding: '0.85rem 1.5rem', backgroundColor: '#070c18', borderBottom: '1px solid rgba(255,255,255,0.06)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '1rem', flexWrap: 'wrap' }}>
          <div style={{ position: 'relative', flex: 1, minWidth: '240px' }}>
            <Search size={16} color="#94a3b8" style={{ position: 'absolute', left: '1rem', top: '50%', transform: 'translateY(-50%)' }} />
            <input
              type="text"
              placeholder="Search by Ref # (e.g. EVL-10001) or Event..."
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              style={{
                width: '100%',
                padding: '0.55rem 1rem 0.55rem 2.5rem',
                backgroundColor: '#1e293b',
                border: '1px solid rgba(13, 148, 136, 0.25)',
                borderRadius: '10px',
                color: '#fff',
                fontSize: '0.85rem',
                outline: 'none'
              }}
            />
          </div>

          <div style={{ display: 'flex', alignItems: 'center', gap: '0.75rem' }}>
            <div style={{ fontSize: '0.82rem', color: '#94a3b8' }}>
              Total Payable: <strong style={{ color: '#2dd4bf', fontSize: '0.95rem' }}>PKR {totalOutstanding.toLocaleString()}</strong>
            </div>
            <button
              onClick={loadUnpaidInvoices}
              disabled={loading}
              className="btn btn-secondary"
              style={{ padding: '0.45rem 0.85rem', fontSize: '0.82rem', borderRadius: '8px' }}
            >
              <RefreshCw size={14} className={loading ? 'animate-spin' : ''} /> Refresh
            </button>
          </div>
        </div>

        {/* Modal Body */}
        <div style={{ padding: '1.5rem', overflowY: 'auto', flex: 1 }}>
          {loading ? (
            <div style={{ textAlign: 'center', padding: '3rem', color: '#94a3b8' }}>
              <RefreshCw size={32} className="animate-spin" style={{ margin: '0 auto 1rem auto', color: '#0d9488' }} />
              <p>Loading unpaid invoices...</p>
            </div>
          ) : filteredInvoices.length === 0 ? (
            <div style={{ textAlign: 'center', padding: '3.5rem 1.5rem', background: 'var(--bg-card-solid)', border: '1px dashed rgba(13, 148, 136, 0.2)', borderRadius: '16px' }}>
              <CheckCircle size={48} color="#0d9488" style={{ margin: '0 auto 1rem auto', opacity: 0.8 }} />
              <h3 style={{ fontSize: '1.15rem', color: '#fff', fontWeight: 700 }}>No Unpaid Invoices Found</h3>
              <p style={{ fontSize: '0.85rem', color: '#94a3b8', maxWidth: '420px', margin: '0.5rem auto 0 auto' }}>
                All your bookings are verified and confirmed! You can view your active passes in <strong>My Tickets</strong>.
              </p>
            </div>
          ) : (
            <div style={{ display: 'flex', flexDirection: 'column', gap: '1.25rem' }}>
              {filteredInvoices.map((inv) => {
                const refKey = inv.bookingRef || String(inv.bookingId || inv.id);
                const remSecs = getRemainingSeconds(inv.expiresAt);
                const isExpired = remSecs <= 0;
                const isPaying = activePayKey === refKey;
                const isVerifying = activeVerifyKey === refKey;
                const isBusy = Boolean(activePayKey || activeVerifyKey);

                return (
                  <div
                    key={refKey}
                    style={{
                      backgroundColor: 'var(--bg-card-solid)',
                      border: isExpired ? '1px solid rgba(239, 68, 68, 0.3)' : '1px solid rgba(13, 148, 136, 0.25)',
                      borderRadius: '16px',
                      padding: 'clamp(0.85rem, 2vw, 1.25rem)',
                      display: 'flex',
                      flexDirection: 'column',
                      gap: '1rem'
                    }}
                  >
                    {/* Header Row */}
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '0.5rem', borderBottom: '1px solid rgba(255,255,255,0.06)', paddingBottom: '0.75rem' }}>
                      <div style={{ display: 'flex', alignItems: 'center', gap: '0.6rem' }}>
                        <span style={{ fontWeight: 800, color: '#2dd4bf', fontSize: '0.95rem' }}>
                          Ref #{inv.bookingRef}
                        </span>
                        <span className="badge" style={{ backgroundColor: isExpired ? 'rgba(239, 68, 68, 0.2)' : 'rgba(245, 158, 11, 0.2)', color: isExpired ? '#fca5a5' : '#fbbf24', fontSize: '0.72rem' }}>
                          {isExpired ? 'Hold Expired' : 'Awaiting PayPro Payment'}
                        </span>
                      </div>

                      {/* 30-Min Timer Badge */}
                      <div style={{
                        display: 'flex',
                        alignItems: 'center',
                        gap: '0.4rem',
                        backgroundColor: isExpired ? 'rgba(239, 68, 68, 0.15)' : 'rgba(13, 148, 136, 0.15)',
                        border: isExpired ? '1px solid rgba(239, 68, 68, 0.3)' : '1px solid rgba(13, 148, 136, 0.3)',
                        borderRadius: '20px',
                        padding: '0.25rem 0.75rem',
                        fontSize: '0.78rem',
                        color: isExpired ? '#fca5a5' : '#2dd4bf',
                        fontWeight: 700
                      }}>
                        <Clock size={14} />
                        <span>Seat Hold: <strong>{formatTimer(remSecs)}</strong></span>
                      </div>
                    </div>

                    {/* Middle Details Grid */}
                    <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: '1rem', alignItems: 'center' }}>
                      <div>
                        <h4 style={{ fontSize: '1.05rem', fontWeight: 800, color: '#fff', marginBottom: '0.25rem' }}>
                          {inv.eventTitle}
                        </h4>
                        <div style={{ fontSize: '0.82rem', color: '#94a3b8', display: 'flex', flexDirection: 'column', gap: '0.2rem' }}>
                          <span>📍 {inv.venueName}</span>
                          <span>📅 {inv.date} • {inv.time}</span>
                          <span>👤 {inv.customerName} ({inv.customerPhone})</span>
                        </div>
                      </div>

                      {/* Amount Box */}
                      <div style={{ backgroundColor: '#1e293b', borderRadius: '12px', padding: '0.85rem 1rem', fontSize: '0.85rem' }}>
                        <div style={{ display: 'flex', justifyContent: 'space-between', color: '#94a3b8', marginBottom: '0.35rem' }}>
                          <span>Amount Due ({inv.quantity || 1} Pass)</span>
                          <span style={{ color: '#fff', fontWeight: 700 }}>PKR {(inv.totalAmount || 0).toLocaleString()}</span>
                        </div>
                        <div style={{ fontSize: '0.73rem', color: '#2dd4bf' }}>
                          ⚡ Instant PayPro Online Checkout
                        </div>
                      </div>
                    </div>

                    {/* PayPro Actions */}
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '0.75rem', paddingTop: '0.5rem', borderTop: '1px solid rgba(255,255,255,0.06)' }}>
                      <button
                        type="button"
                        onClick={() => handleCancelInvoice(refKey)}
                        disabled={isBusy}
                        style={{ background: 'transparent', border: 'none', color: '#f87171', fontSize: '0.8rem', cursor: isBusy ? 'not-allowed' : 'pointer', display: 'flex', alignItems: 'center', gap: '0.35rem' }}
                      >
                        <Trash2 size={13} /> Cancel Invoice
                      </button>

                      <div style={{ display: 'flex', alignItems: 'center', gap: '0.6rem', flexWrap: 'wrap' }}>
                        <button
                          type="button"
                          onClick={() => handleVerifyPayProStatus(inv)}
                          disabled={isBusy}
                          className="btn btn-secondary"
                          style={{
                            padding: '0.55rem 0.9rem',
                            fontSize: '0.82rem',
                            borderRadius: '10px',
                            display: 'inline-flex',
                            alignItems: 'center',
                            gap: '0.35rem',
                            cursor: isBusy ? 'not-allowed' : 'pointer'
                          }}
                        >
                          <RefreshCw size={13} className={isVerifying ? 'animate-spin' : ''} />
                          <span>{isVerifying ? 'Checking...' : 'Verify Status'}</span>
                        </button>

                        <button
                          type="button"
                          onClick={() => handlePayWithPayPro(inv)}
                          disabled={isBusy || isExpired}
                          className="btn btn-primary"
                          style={{
                            padding: '0.55rem 1.1rem',
                            fontSize: '0.84rem',
                            fontWeight: 700,
                            borderRadius: '10px',
                            display: 'inline-flex',
                            alignItems: 'center',
                            gap: '0.4rem',
                            cursor: (isBusy || isExpired) ? 'not-allowed' : 'pointer',
                            opacity: (isBusy || isExpired) ? 0.6 : 1
                          }}
                        >
                          {isPaying ? (
                            <>
                              <RefreshCw size={14} className="animate-spin" />
                              <span>Redirecting...</span>
                            </>
                          ) : (
                            <>
                              <ExternalLink size={14} />
                              <span>Pay Now via PayPro</span>
                            </>
                          )}
                        </button>
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
