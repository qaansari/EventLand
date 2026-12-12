import { generateTicketQrDataUrl, generateTicketQrSvg } from './qrGenerator';
import { getEventImageUrl } from '../services/api';

function escapeHtml(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

const SYNTHETIC_SEAT_LABEL_RE = /^(\d+\s*ticket\s*pass(es)?|general\s*admission|\d+\s*pass(es)?)$/i;

/**
 * Formats ticket count and mapped seat numbers:
 * - Categorized events: "2 Tickets" (number of tickets only)
 * - Seat-mapped events: "2 Tickets (A-12, A-13)" (comma-separated seat # in brackets)
 */
export function formatTicketSeatsSummary(ticketData = {}) {
  const seats = Array.isArray(ticketData.seats) ? ticketData.seats : [];
  const isCategorized = String(ticketData.ticketingType || '').toLowerCase() === 'categorized';

  const realSeatLabels = isCategorized
    ? []
    : seats
        .map((s) => {
          if (typeof s === 'string') return s.trim();
          return String(
            s?.label || s?.seatLabel || (typeof s?.id === 'string' ? s.id.split('-').pop() : '')
          ).trim();
        })
        .filter((lbl) => lbl && !SYNTHETIC_SEAT_LABEL_RE.test(lbl));

  const count = Number(
    ticketData.seatCount ||
      (realSeatLabels.length > 0 ? realSeatLabels.length : 0) ||
      ticketData.quantity ||
      seats.length ||
      1
  );
  const ticketWord = count === 1 ? 'Ticket' : 'Tickets';

  if (realSeatLabels.length > 0) {
    return `${count} ${ticketWord} (${realSeatLabels.join(', ')})`;
  }
  return `${count} ${ticketWord}`;
}

async function fetchBlobAsDataUrl(url, signal) {
  const res = await fetch(url, { mode: 'cors', cache: 'no-store', signal });
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  const blob = await res.blob();
  const dataUrl = await new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onloadend = () => resolve(String(reader.result || ''));
    reader.onerror = reject;
    reader.readAsDataURL(blob);
  });
  if (!dataUrl) throw new Error('Empty data URL');
  return dataUrl;
}

async function loadImageAsDataUrl(url) {
  if (!url) return { src: '', isDataUrl: false };
  if (url.startsWith('data:') || url.startsWith('blob:')) return { src: url, isDataUrl: true };

  const controller = new AbortController();
  const timeoutId = setTimeout(() => controller.abort(), 8000);
  try {
    const dataUrl = await fetchBlobAsDataUrl(url, controller.signal);
    return { src: dataUrl, isDataUrl: true };
  } catch {
    // Retry once with a cache-busting query param in case a proxy/CDN cached a non-CORS response
    if (url.startsWith('http://') || url.startsWith('https://')) {
      try {
        const sep = url.includes('?') ? '&' : '?';
        const dataUrl = await fetchBlobAsDataUrl(`${url}${sep}_cb=${Date.now()}`, controller.signal);
        return { src: dataUrl, isDataUrl: true };
      } catch {
        // Fall through to raw URL fallback
      }
    }
    return { src: url, isDataUrl: false };
  } finally {
    clearTimeout(timeoutId);
  }
}

/**
 * Exports a landscape, rounded, single-page official EventLand PDF E-Ticket (${ticketNumber}.pdf)
 * with zero outer body padding, larger centered EventLand logo, actual 1200x500 landscape banner,
 * categorized/seat-mapped formatting, and an inline vector SVG QR code for gate check-in.
 */
export async function exportTicketPdf(ticketData = {}) {
  const rawNumber =
    ticketData.ticketId ||
    ticketData.bookingRef ||
    ticketData.bookingNumber ||
    ticketData.bookingId ||
    ticketData.id ||
    'EVL-TICKET';
  const cleanTicketNumber =
    String(rawNumber).trim().replace(/^#+/, '').replace(/[^a-zA-Z0-9_-]/g, '_') || 'EVL-TICKET';
  const fileName = `${cleanTicketNumber}.pdf`;

  const [{ default: html2canvas }, { jsPDF }] = await Promise.all([
    import('html2canvas'),
    import('jspdf')
  ]);

  let offscreenContainer = null;

  try {
    offscreenContainer = document.createElement('div');
    offscreenContainer.style.position = 'fixed';
    offscreenContainer.style.top = '0';
    offscreenContainer.style.left = '-9999px';
    offscreenContainer.style.width = '900px';
    offscreenContainer.style.zIndex = '999999';
    offscreenContainer.style.pointerEvents = 'none';
    offscreenContainer.style.background = 'transparent';
    offscreenContainer.style.padding = '0';
    offscreenContainer.style.fontFamily = "'Inter', 'Poppins', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif";

    const {
      eventTitle = 'EventLand Live Event',
      banner = '',
      venue = 'EventLand Partner Venue',
      cityName = '',
      date = '',
      time = '',
      showTitle = '',
      showDateTime = '',
      attendeeName = 'Pass Holder'
    } = ticketData;

    const rawBannerInput = banner || ticketData.eventBanner || ticketData.bannerUrl || '';
    const rawBanner = rawBannerInput
      ? (rawBannerInput.startsWith('data:') || rawBannerInput.startsWith('blob:')
          ? rawBannerInput
          : getEventImageUrl(rawBannerInput))
      : '';
    const categoryName =
      ticketData.ticketTierName ||
      ticketData.tierName ||
      ticketData.category ||
      ticketData.ticketTier ||
      'Standard Pass';
    const seatsSummary = formatTicketSeatsSummary(ticketData);
    const fullShowDateTime =
      showDateTime || (date && time ? `${date} at ${time}` : date || 'Scheduled Event Slot');
    const venueDisplay = cityName && !venue.toLowerCase().includes(cityName.toLowerCase())
      ? `${venue}, ${cityName}`
      : venue;

    const qrInput = {
      ticketId: cleanTicketNumber,
      bookingRef: cleanTicketNumber,
      eventTitle,
      attendeeName
    };
    const [qrSvg, qrDataUrl, logoLoaded, bannerLoaded] = await Promise.all([
      generateTicketQrSvg(qrInput),
      generateTicketQrDataUrl(qrInput),
      loadImageAsDataUrl('/logo-full.png'),
      loadImageAsDataUrl(rawBanner)
    ]);
    const qrMarkup = qrSvg
      ? qrSvg.replace('width="156" height="156"', 'width="168" height="168"')
      : `<img src="${qrDataUrl}" alt="Gate Check-in QR" style="width: 168px; height: 168px; display: block;" />`;

    const logoSrc = logoLoaded.src || '/logo-full.png';
    const bannerSrc = bannerLoaded.src;

    offscreenContainer.innerHTML = `
      <div style="
        width: 900px;
        min-height: 515px;
        background: linear-gradient(155deg, #0e1a2f 0%, #091222 100%);
        border: 1.5px solid rgba(45, 212, 191, 0.45);
        border-radius: 26px;
        overflow: hidden;
        color: #ffffff;
        display: flex;
        flex-direction: row;
        position: relative;
        box-sizing: border-box;
      ">
        <!-- Left Main Event & Pass Section -->
        <div style="flex: 1; display: flex; flex-direction: column; justify-content: space-between; min-width: 0;">
          <!-- Centralized Larger Logo Header -->
          <div style="
            background: linear-gradient(135deg, #0b1324 0%, #162238 100%);
            padding: 12px 22px;
            display: flex;
            align-items: center;
            justify-content: space-between;
            border-bottom: 1px solid rgba(45, 212, 191, 0.2);
          ">
            <div style="width: 110px;"></div>
            <img src="${escapeHtml(logoSrc)}" alt="EventLand" style="height: 66px; width: auto; object-fit: contain; display: block;" onerror="this.src='/logo-icon.png'" />
            <span style="font-size: 11px; background: rgba(45, 212, 191, 0.14); border: 1px solid rgba(45, 212, 191, 0.45); color: #2dd4bf; padding: 4px 10px; border-radius: 9999px; font-weight: 800; letter-spacing: 0.04em;">
              #${escapeHtml(cleanTicketNumber)}
            </span>
          </div>

          <!-- Landscape 1200x500 Event Banner -->
          ${bannerSrc ? `
            <div style="width: 100%; height: 210px; background: #070c18; border-bottom: 1px solid rgba(45, 212, 191, 0.25); overflow: hidden; flex-shrink: 0;">
              <img src="${escapeHtml(bannerSrc)}" alt="${escapeHtml(eventTitle)}" style="width: 100%; height: 100%; object-fit: cover; display: block;" />
            </div>
          ` : ''}

          <!-- Event & Seat Details -->
          <div style="flex: 1; padding: 14px 22px 16px; display: flex; flex-direction: column; justify-content: space-between; gap: 10px;">
            <div>
              <span style="display: inline-block; font-size: 9.5px; font-weight: 800; color: #2dd4bf; text-transform: uppercase; letter-spacing: 0.08em; margin-bottom: 2px;">
                OFFICIAL DIGITAL ENTRY PASS
              </span>
              <h2 style="font-size: 18px; font-weight: 900; color: #ffffff; margin: 0 0 3px 0; line-height: 1.2;">
                ${escapeHtml(eventTitle)}
              </h2>
              <p style="font-size: 12px; color: #94a3b8; margin: 0; font-weight: 600;">
                📍 ${escapeHtml(venueDisplay)}
              </p>
            </div>

            <div style="
              background: linear-gradient(135deg, rgba(13, 148, 136, 0.16), rgba(15, 23, 42, 0.65));
              border: 1px solid rgba(45, 212, 191, 0.3);
              border-radius: 10px;
              padding: 9px 14px;
              display: flex;
              justify-content: space-between;
              align-items: center;
              gap: 10px;
            ">
              <div>
                <span style="display: block; font-size: 9.5px; color: #2dd4bf; font-weight: 800; text-transform: uppercase;">SHOW DATE &amp; TIME</span>
                <span style="font-size: 12.5px; font-weight: 800; color: #ffffff;">${escapeHtml(fullShowDateTime)}</span>
              </div>
              <div style="text-align: right;">
                <span style="display: block; font-size: 9.5px; color: #2dd4bf; font-weight: 800; text-transform: uppercase;">SHOW SLOT</span>
                <span style="font-size: 12.5px; font-weight: 800; color: #2dd4bf;">${escapeHtml(showTitle || time || 'Main Show')}</span>
              </div>
            </div>

            <div style="
              display: grid;
              grid-template-columns: 1fr 1fr 1fr;
              gap: 10px;
              background: rgba(7, 12, 24, 0.55);
              border: 1px solid rgba(255, 255, 255, 0.07);
              padding: 10px 14px;
              border-radius: 12px;
            ">
              <div>
                <span style="display: block; font-size: 9.5px; color: #94a3b8; font-weight: 700; text-transform: uppercase;">PASS HOLDER</span>
                <span style="font-size: 13px; font-weight: 800; color: #ffffff;">${escapeHtml(attendeeName)}</span>
              </div>
              <div>
                <span style="display: block; font-size: 9.5px; color: #94a3b8; font-weight: 700; text-transform: uppercase;">TICKET TIER</span>
                <span style="font-size: 13px; font-weight: 800; color: #38bdf8;">${escapeHtml(categoryName)}</span>
              </div>
              <div>
                <span style="display: block; font-size: 9.5px; color: #94a3b8; font-weight: 700; text-transform: uppercase;">SEATS / PASSES</span>
                <span style="font-size: 13px; font-weight: 800; color: #2dd4bf;">${escapeHtml(seatsSummary)}</span>
              </div>
            </div>
          </div>
        </div>

        <!-- Vertical Perforated Tear Line -->
        <div style="position: relative; width: 22px; display: flex; justify-content: center; flex-shrink: 0;">
          <div style="height: 100%; border-left: 2px dashed rgba(45, 212, 191, 0.4); margin: 14px 0;"></div>
        </div>

        <!-- Right QR Check-In Stub (Stops cleanly right after SCAN AT GATE FOR CHECK-IN) -->
        <div style="width: 248px; padding: 20px 18px; display: flex; flex-direction: column; justify-content: center; align-items: center; text-align: center; background: rgba(7, 12, 24, 0.35); flex-shrink: 0;">
          <div style="
            background: #ffffff;
            padding: 11px;
            border-radius: 18px;
            border: 2px solid #2dd4bf;
            box-shadow: 0 8px 24px rgba(13, 148, 136, 0.3);
          ">
            ${qrMarkup}
          </div>
          <div style="font-size: 11.5px; color: #2dd4bf; margin-top: 14px; font-weight: 800; letter-spacing: 0.05em;">
            ✓ SCAN AT GATE FOR CHECK-IN
          </div>
        </div>
      </div>
    `;

    document.body.appendChild(offscreenContainer);

    const imgs = Array.from(offscreenContainer.querySelectorAll('img'));
    await Promise.all(
      imgs.map(
        (img) =>
          new Promise((resolve) => {
            if (img.complete) return resolve();
            img.addEventListener('load', resolve, { once: true });
            img.addEventListener('error', resolve, { once: true });
            setTimeout(resolve, 2500);
          })
      )
    );
    await new Promise((resolve) => setTimeout(resolve, 100));

    const canvas = await html2canvas(offscreenContainer, {
      scale: 2.5,
      useCORS: true,
      allowTaint: false,
      backgroundColor: null,
      logging: false,
      scrollX: 0,
      scrollY: 0
    });

    const imgData = canvas.toDataURL('image/png', 1.0);
    const pageWidthMm = 238;
    const pageHeightMm = (canvas.height / canvas.width) * pageWidthMm;

    const pdf = new jsPDF({
      orientation: 'landscape',
      unit: 'mm',
      format: [pageWidthMm, pageHeightMm]
    });

    pdf.addImage(imgData, 'PNG', 0, 0, pageWidthMm, pageHeightMm, undefined, 'FAST');
    pdf.save(fileName);

    return { success: true, fileName, ticketNumber: cleanTicketNumber };
  } finally {
    if (offscreenContainer && document.body.contains(offscreenContainer)) {
      document.body.removeChild(offscreenContainer);
    }
  }
}
