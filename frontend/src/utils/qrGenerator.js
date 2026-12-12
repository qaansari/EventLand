import QRCode from 'qrcode';

/**
 * Resolves the authoritative gate check-in verification URL for an E-Ticket.
 * Scanning this URL with any camera or Gate Scanner opens /verify/:ticketId.
 */
export function getTicketVerifyUrl(ticket) {
  const ticketId = ticket?.ticketId || ticket?.bookingRef || ticket?.id || 'EVL-100001';
  const origin = (typeof window !== 'undefined' && window.location?.origin)
    ? window.location.origin
    : 'https://eventland.pk';
  return `${origin}/verify/${encodeURIComponent(String(ticketId).trim())}`;
}

/**
 * Generates a real, high-resolution base64 PNG QR Code data URL for an E-Ticket.
 */
export async function generateTicketQrDataUrl(ticket) {
  if (!ticket) return '';
  const verifyUrl = getTicketVerifyUrl(ticket);

  try {
    return await QRCode.toDataURL(verifyUrl, {
      width: 320,
      margin: 1,
      color: {
        dark: '#07131b',
        light: '#ffffff'
      },
      errorCorrectionLevel: 'H'
    });
  } catch (err) {
    console.error('Failed to generate real QR Code data URL:', err);
    return '';
  }
}

/**
 * Generates a crisp inline SVG QR Code string for zero-latency DOM & html2canvas PDF rendering.
 */
export async function generateTicketQrSvg(ticket) {
  if (!ticket) return '';
  const verifyUrl = getTicketVerifyUrl(ticket);

  try {
    const svg = await QRCode.toString(verifyUrl, {
      type: 'svg',
      width: 156,
      margin: 1,
      color: {
        dark: '#07131b',
        light: '#ffffff'
      },
      errorCorrectionLevel: 'H'
    });
    return svg.replace('<svg ', '<svg width="156" height="156" style="display:block;" ');
  } catch (err) {
    console.error('Failed to generate SVG QR Code:', err);
    return '';
  }
}
