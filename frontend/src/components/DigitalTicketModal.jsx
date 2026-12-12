import React, { useState, useEffect, useRef } from 'react';
import { X, Download, CheckCircle2, ShieldCheck, ScanLine, RefreshCw } from 'lucide-react';
import { useToast } from '../context/ToastContext';
import { exportTicketPdf, formatTicketSeatsSummary } from '../utils/ticketPdfExporter';
import { generateTicketQrDataUrl, generateTicketQrSvg } from '../utils/qrGenerator';

export default function DigitalTicketModal({ ticket, onClose }) {
  const { showSuccess, showError } = useToast();
  const ticketCardRef = useRef(null);
  const [isExporting, setIsExporting] = useState(false);
  const [scannerState, setScannerState] = useState('closed'); // 'closed' | 'scanning' | 'verified'
  const isScannerOpen = scannerState !== 'closed';
  const scannerStatus = scannerState === 'closed' ? 'idle' : scannerState;
  const [qrDataUrl, setQrDataUrl] = useState('');
  const [qrSvg, setQrSvg] = useState('');

  useEffect(() => {
    let active = true;
    if (ticket) {
      Promise.all([generateTicketQrSvg(ticket), generateTicketQrDataUrl(ticket)]).then(([svg, url]) => {
        if (!active) return;
        if (svg) setQrSvg(svg);
        if (url) setQrDataUrl(url);
      });
    }
    return () => { active = false; };
  }, [ticket]);

  // Paid & Verified check: Only confirmed/verified bookings unlock the official gate pass
  const statusStr = (ticket?.paymentStatus || ticket?.status || '').toString().toLowerCase();
  const isVerified = statusStr === 'verified' || statusStr === 'confirmed' || statusStr === 'paid';
  const bannerUrl = ticket?.eventBanner || ticket?.banner || ticket?.bannerUrl;
  const seatCount = ticket?.seatCount || (ticket?.seats || []).length || ticket?.quantity || 1;
  const categoryName = ticket?.ticketTierName || ticket?.tierName || ticket?.category || ticket?.ticketTier || 'Standard Pass';
  const rawSeats = (ticket.seats || []).map((s) => s.label || (typeof s.id === 'string' ? s.id.split('-').pop() : s.id)).join(', ');

  const handleExportPdf = async () => {
    if (isExporting) return;
    setIsExporting(true);
    try {
      const res = await exportTicketPdf({ ...ticket, banner: bannerUrl, seatCount });
      showSuccess('E-Ticket Exported 📥', `${res?.fileName || 'E-Ticket'} downloaded successfully!`);
    } catch (err) {
      console.error('Failed to export PDF:', err);
      showError('Export Failed', 'Unable to export E-Ticket PDF. Please try again.');
    } finally {
      setIsExporting(false);
    }
  };

  const handleSimulateScan = () => {
    setScannerState('scanning');
    setTimeout(() => {
      setScannerState('verified');
    }, 1500);
  };

  return (
    <div className="modal-overlay">
      <div className="modal-content" onClick={(e) => e.stopPropagation()} style={{ maxWidth: '600px' }}>
        {/* Header */}
        <div style={{
          padding: '1.25rem 1.5rem',
          borderBottom: '1px solid rgba(13, 148, 136, 0.15)',
          display: 'flex',
          justifyContent: 'space-between',
          alignItems: 'center'
        }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: '0.5rem' }}>
            <CheckCircle2 color={isVerified ? "#0d9488" : "#f59e0b"} size={22} />
            <div>
              <h2 style={{ fontSize: '1.2rem', fontWeight: 800, color: '#fff' }}>Official Digital E-Ticket</h2>
              <span style={{ fontSize: '0.75rem', color: isVerified ? '#2dd4bf' : '#fbbf24', fontWeight: 600 }}>
                Status: {isVerified ? 'Active & Verified (Confirmed)' : '⏳ Awaiting Admin Payment Verification'}
              </span>
            </div>
          </div>
          <button
            onClick={onClose}
            style={{
              background: 'rgba(255, 255, 255, 0.1)',
              border: 'none',
              borderRadius: '50%',
              width: '36px',
              height: '36px',
              color: '#fff',
              cursor: 'pointer',
              display: 'flex',
              alignItems: 'center',
              justifyContent: 'center'
            }}
          >
            <X size={20} />
          </button>
        </div>

        {/* Ticket Graphic Body */}
        <div style={{ padding: 'clamp(1rem, 2.5vw, 1.5rem)' }}>
          <div ref={ticketCardRef} style={{
            background: 'linear-gradient(135deg, #0d212e 0%, #06111a 100%)',
            border: '2px dashed rgba(13, 148, 136, 0.45)',
            borderRadius: '20px',
            overflow: 'hidden',
            boxShadow: '0 15px 30px rgba(0, 0, 0, 0.5)',
            position: 'relative'
          }}>
            {/* Ticket Brand Header */}
            <div style={{
              background: 'linear-gradient(135deg, #0b1324 0%, #162238 100%)',
              color: '#ffffff',
              padding: '0.9rem 1.25rem',
              display: 'flex',
              justifyContent: 'space-between',
              alignItems: 'center',
              borderBottom: '1px solid rgba(45, 212, 191, 0.2)'
            }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: '0.6rem' }}>
                <img
                  src="/logo-full.png"
                  alt="EventLand"
                  style={{ height: '46px', width: 'auto', objectFit: 'contain' }}
                  onError={(e) => { e.currentTarget.src = '/logo-icon.png'; }}
                />
              </div>
              <div style={{ display: 'flex', alignItems: 'center', gap: '0.4rem', flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                <span style={{ fontSize: '0.72rem', background: 'rgba(45, 212, 191, 0.14)', border: '1px solid rgba(45, 212, 191, 0.45)', color: '#2dd4bf', padding: '0.2rem 0.6rem', borderRadius: '9999px', fontWeight: 800 }}>
                  #{ticket.ticketId || ticket.bookingRef || ticket.id || 'EVL-TICKET'}
                </span>
                <span style={{ fontSize: '0.72rem', background: isVerified ? 'linear-gradient(135deg, #0d9488, #059669)' : '#d97706', color: '#ffffff', padding: '0.2rem 0.65rem', borderRadius: '9999px', fontWeight: 800 }}>
                  {isVerified ? 'CONFIRMED ✓' : 'AWAITING VERIFICATION'}
                </span>
              </div>
            </div>

            {/* Event Show Banner Image */}
            {bannerUrl && (
              <div style={{ width: '100%', position: 'relative', background: '#070c18', borderBottom: '1px solid rgba(13, 148, 136, 0.2)' }}>
                <img
                  src={bannerUrl}
                  alt={ticket.eventTitle}
                  style={{ width: '100%', height: 'auto', maxHeight: '240px', objectFit: 'cover', display: 'block' }}
                  onError={(e) => e.target.style.display = 'none'}
                />
              </div>
            )}

            {/* Main Pass Body */}
            <div className="digital-ticket-layout" style={{ padding: '1.25rem', display: 'flex', flexDirection: 'column' }}>
              <h3 style={{ fontSize: '1.3rem', fontWeight: 900, color: '#fff', marginBottom: '0.35rem' }}>
                {ticket.eventTitle}
              </h3>
              <p style={{ fontSize: '0.82rem', color: '#94a3b8', marginBottom: '1rem', fontWeight: 600 }}>
                📍 {ticket.venue || ticket.eventVenue || 'Arts Council of Pakistan'}
              </p>

              {/* Show Schedule Box */}
              <div style={{ background: 'rgba(13, 148, 136, 0.12)', border: '1px solid rgba(13, 148, 136, 0.3)', borderRadius: '10px', padding: '0.75rem 1rem', marginBottom: '1rem', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '0.5rem' }}>
                <div>
                  <span style={{ display: 'block', fontSize: '0.65rem', color: '#2dd4bf', fontWeight: 800, textTransform: 'uppercase' }}>📅 SHOW DATE & TIME</span>
                  <span style={{ fontSize: '0.9rem', fontWeight: 800, color: '#fff' }}>
                    {ticket.showDateTime || (ticket.date ? `${ticket.date}${ticket.time ? ` @ ${ticket.time}` : ''}` : 'Jan 10, 2027 @ 8:00 PM PKT')}
                  </span>
                </div>
                <div style={{ textAlign: 'right' }}>
                  <span style={{ display: 'block', fontSize: '0.65rem', color: '#2dd4bf', fontWeight: 800, textTransform: 'uppercase' }}>⏰ SHOW SLOT / TIME</span>
                  <span style={{ fontSize: '0.9rem', fontWeight: 800, color: '#2dd4bf' }}>{ticket.time || ticket.showTitle || '8:00 PM PKT'}</span>
                </div>
              </div>

              {/* Grid Specifications */}
              <div className="digital-ticket-details-grid" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '0.75rem', marginBottom: '1.25rem', backgroundColor: 'rgba(0,0,0,0.3)', padding: '0.85rem', borderRadius: '12px' }}>
                <div>
                  <span style={{ display: 'block', fontSize: '0.68rem', color: '#94a3b8', fontWeight: 700 }}>PASS HOLDER</span>
                  <span style={{ fontSize: '0.88rem', fontWeight: 800, color: '#fff' }}>{ticket.attendeeName}</span>
                </div>
                <div>
                  <span style={{ display: 'block', fontSize: '0.68rem', color: '#94a3b8', fontWeight: 700 }}>🎫 TICKET TIER / CATEGORY</span>
                  <span style={{ fontSize: '0.88rem', fontWeight: 800, color: '#38bdf8' }}>
                    {categoryName}
                  </span>
                </div>
                <div style={{ gridColumn: 'span 2' }}>
                  <span style={{ display: 'block', fontSize: '0.68rem', color: '#94a3b8', fontWeight: 700 }}>RESERVED SEATS & TIER SPECIFICATIONS</span>
                  <span style={{ fontSize: '0.88rem', fontWeight: 800, color: '#2dd4bf' }}>
                    Tier: <strong>{categoryName}</strong> • {formatTicketSeatsSummary({ ...ticket, seatCount })}
                  </span>
                </div>
                <div>
                  <span style={{ display: 'block', fontSize: '0.68rem', color: '#94a3b8', fontWeight: 700 }}>TOTAL PAID (PKR)</span>
                  <span style={{ fontSize: '0.88rem', fontWeight: 800, color: '#34d399' }}>
                    PKR {(ticket.totalPaid ?? 0).toLocaleString()}
                  </span>
                </div>
                <div>
                  <span style={{ display: 'block', fontSize: '0.68rem', color: '#94a3b8', fontWeight: 700 }}>🕒 BOOKED AT</span>
                  <span style={{ fontSize: '0.82rem', fontWeight: 700, color: '#cbd5e1' }}>
                    {ticket.bookingTime || 'Aug 27, 2026'}
                  </span>
                </div>
              </div>

              {/* Ticketwala-Style Perforated Tear-Line + Real QR Code Display ONLY when Verified */}
              {isVerified ? (
                <>
                  <div style={{ position: 'relative', height: '24px', display: 'flex', alignItems: 'center', margin: '0.25rem -1.25rem 0.75rem' }}>
                    <div style={{ position: 'absolute', left: '-12px', width: '24px', height: '24px', borderRadius: '50%', background: '#070c18', borderRight: '1.5px solid rgba(45, 212, 191, 0.35)' }} />
                    <div style={{ width: '100%', borderTop: '2px dashed rgba(45, 212, 191, 0.35)', margin: '0 16px' }} />
                    <div style={{ position: 'absolute', right: '-12px', width: '24px', height: '24px', borderRadius: '50%', background: '#070c18', borderLeft: '1.5px solid rgba(45, 212, 191, 0.35)' }} />
                  </div>

                  <div className="digital-ticket-qr" style={{ textAlign: 'center', margin: '0.5rem 0 0.85rem' }}>
                    <div style={{
                      display: 'inline-block',
                      backgroundColor: '#ffffff',
                      padding: '0.75rem',
                      borderRadius: '16px',
                      border: '2px solid #2dd4bf',
                      boxShadow: '0 8px 24px rgba(13, 148, 136, 0.3)'
                    }}>
                      {qrSvg ? (
                        <div
                          aria-label={`Real QR Code Pass for ${ticket.ticketId || 'E-Ticket'}`}
                          dangerouslySetInnerHTML={{ __html: qrSvg }}
                        />
                      ) : qrDataUrl ? (
                        <img
                          src={qrDataUrl}
                          alt={`Real QR Code Pass for ${ticket.ticketId || 'E-Ticket'}`}
                          style={{ width: '156px', height: '156px', display: 'block', borderRadius: '4px' }}
                        />
                      ) : (
                        <div style={{ width: '156px', height: '156px', display: 'flex', alignItems: 'center', justifyContent: 'center', color: '#64748b', fontSize: '0.8rem', fontWeight: 600 }}>
                          Generating Real QR...
                        </div>
                      )}
                    </div>
                    <span style={{ display: 'block', fontSize: '0.78rem', color: '#2dd4bf', marginTop: '0.55rem', fontWeight: 800, letterSpacing: '0.03em' }}>
                      ✓ SCAN AT GATE FOR CHECK-IN
                    </span>
                  </div>
                </>
              ) : (
                <div style={{ background: 'rgba(245, 158, 11, 0.1)', border: '1px dashed #f59e0b', borderRadius: '16px', padding: '1.25rem', textAlign: 'center', margin: '1rem 0' }}>
                  <span style={{ fontSize: '1.8rem', display: 'block', marginBottom: '0.25rem' }}>⏳</span>
                  <h4 style={{ color: '#fbbf24', fontSize: '0.95rem', fontWeight: 800, marginBottom: '0.3rem' }}>
                    Booking Pending Payment Verification
                  </h4>
                  <p style={{ color: '#cbd5e1', fontSize: '0.8rem', maxWidth: '460px', margin: '0 auto', lineHeight: 1.4 }}>
                    Your bank payment proof for Booking <strong>#{ticket.ticketId || ticket.id}</strong> is currently being verified by SuperAdmin/Admin. Your official scannable QR Gate Code and PDF download will be unlocked automatically once approved.
                  </p>
                </div>
              )}

              {/* Security Barcode & Ticket Number Strip */}
              {isVerified && (
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', borderTop: '1px dashed rgba(13, 148, 136, 0.3)', paddingTop: '0.85rem', marginTop: '0.25rem' }}>
                  <div>
                    <div style={{ fontSize: '0.62rem', color: '#64748b', fontWeight: 800, textTransform: 'uppercase' }}>SECURITY VERIFICATION REF</div>
                    <div style={{ fontSize: '0.95rem', fontWeight: 900, color: '#2dd4bf', letterSpacing: '0.05em' }}>
                      {ticket.ticketId || ticket.bookingRef || ticket.id || 'EVL-TICKET'}
                    </div>
                  </div>
                  <svg viewBox="0 0 120 36" width="110" height="32">
                    <rect x="0" y="0" width="3" height="36" fill="#2dd4bf"/>
                    <rect x="5" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="9" y="0" width="5" height="36" fill="#2dd4bf"/>
                    <rect x="16" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="20" y="0" width="3" height="36" fill="#2dd4bf"/>
                    <rect x="25" y="0" width="6" height="36" fill="#2dd4bf"/>
                    <rect x="33" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="37" y="0" width="4" height="36" fill="#2dd4bf"/>
                    <rect x="43" y="0" width="5" height="36" fill="#2dd4bf"/>
                    <rect x="50" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="54" y="0" width="6" height="36" fill="#2dd4bf"/>
                    <rect x="62" y="0" width="3" height="36" fill="#2dd4bf"/>
                    <rect x="67" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="71" y="0" width="5" height="36" fill="#2dd4bf"/>
                    <rect x="78" y="0" width="3" height="36" fill="#2dd4bf"/>
                    <rect x="83" y="0" width="6" height="36" fill="#2dd4bf"/>
                    <rect x="91" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="95" y="0" width="4" height="36" fill="#2dd4bf"/>
                    <rect x="101" y="0" width="2" height="36" fill="#2dd4bf"/>
                    <rect x="105" y="0" width="5" height="36" fill="#2dd4bf"/>
                    <rect x="112" y="0" width="3" height="36" fill="#2dd4bf"/>
                    <rect x="117" y="0" width="3" height="36" fill="#2dd4bf"/>
                  </svg>
                </div>
              )}

              <div style={{ fontSize: '0.65rem', color: '#64748b', textAlign: 'center', marginTop: '0.6rem', fontWeight: 600 }}>
                EventLand Pakistan • Official Ticketing & Auditorium Platform
              </div>
            </div>
          </div>

          {/* Action Buttons: Only Enabled when Verified */}
          {isVerified ? (
            <div className="digital-ticket-actions" style={{ display: 'flex', gap: '0.75rem', marginTop: '1.5rem', flexWrap: 'wrap' }}>
              <button
                onClick={handleExportPdf}
                disabled={isExporting}
                className="btn btn-primary"
                style={{
                  flexGrow: 1,
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'center',
                  gap: '0.5rem',
                  opacity: isExporting ? 0.7 : 1,
                  cursor: isExporting ? 'not-allowed' : 'pointer'
                }}
              >
                {isExporting ? (
                  <>
                    <RefreshCw size={18} className="animate-spin" /> Exporting PDF...
                  </>
                ) : (
                  <>
                    <Download size={18} /> Export to PDF
                  </>
                )}
              </button>

              <button
                onClick={handleSimulateScan}
                className="btn btn-secondary"
                style={{ display: 'flex', alignItems: 'center', gap: '0.4rem' }}
              >
                <ScanLine size={18} color="#0d9488" /> Gatekeeper Scanner Simulator
              </button>
            </div>
          ) : (
            <div style={{ marginTop: '1.25rem', textAlign: 'center' }}>
              <button disabled className="btn btn-secondary" style={{ width: '100%', opacity: 0.6, cursor: 'not-allowed' }}>
                🔒 Download Locked (Awaiting Admin Verification)
              </button>
            </div>
          )}

          {/* Gatekeeper Simulator Modal View */}
          {isScannerOpen && (
            <div style={{
              marginTop: '1.25rem',
              backgroundColor: '#070c18',
              border: '1px solid #0d9488',
              borderRadius: '14px',
              padding: '1.25rem',
              textAlign: 'center',
              animation: 'fadeIn 0.3s ease'
            }}>
              <h4 style={{ fontSize: '0.95rem', color: '#2dd4bf', fontWeight: 800, marginBottom: '0.5rem' }}>
                GATEKEEPER VALIDATION SIMULATOR
              </h4>
              {scannerStatus === 'scanning' ? (
                <div style={{ color: '#f59e0b', fontSize: '0.9rem' }}>
                  Scanning QR code token... verifying database...
                </div>
              ) : (
                <div style={{ backgroundColor: 'rgba(13, 148, 136, 0.15)', padding: '0.85rem', borderRadius: '10px', color: '#2dd4bf', fontWeight: 700 }}>
                  <ShieldCheck size={28} style={{ display: 'block', margin: '0 auto 0.4rem' }} />
                  ENTRY APPROVED - TICKET VALID FOR {ticket.attendeeName} ({(ticket.seats || []).length} SEATS)
                </div>
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
