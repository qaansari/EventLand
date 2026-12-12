import { describe, it, expect } from 'vitest';
import { sanitizeCsvCell } from './exportUtils';
import { getPaymentStatusMeta } from '../components/admin/AdminBookingsTab';
import { generateTicketQrSvg, getTicketVerifyUrl } from './qrGenerator';
import { formatTicketSeatsSummary } from './ticketPdfExporter';

describe('exportUtils.sanitizeCsvCell', () => {
  it('neutralizes Excel formula injection prefixes', () => {
    expect(sanitizeCsvCell('=1+1')).toBe('"\'=1+1"');
    expect(sanitizeCsvCell('+SUM(A1)')).toBe('"\'+SUM(A1)"');
    expect(sanitizeCsvCell('-cmd|calc')).toBe('"\'-cmd|calc"');
    expect(sanitizeCsvCell('@IMPORTXML')).toBe('"\'@IMPORTXML"');
  });

  it('escapes double quotes properly', () => {
    expect(sanitizeCsvCell('VIP "Front" Row')).toBe('"VIP ""Front"" Row"');
  });
});

describe('AdminBookingsTab.getPaymentStatusMeta', () => {
  it('distinguishes all payment states without collapsing non-paid into Paid', () => {
    expect(getPaymentStatusMeta({ paymentStatus: 'Paid', status: 'Confirmed' }).isPaid).toBe(true);
    expect(getPaymentStatusMeta({ paymentStatus: 'Pending', status: 'Pending' }).key).toBe('AwaitingPayment');
    expect(getPaymentStatusMeta({ paymentStatus: 'PendingVerification', bankTransactionRef: 'TID123' }).key).toBe('PendingVerification');
    expect(getPaymentStatusMeta({ paymentStatus: 'Failed' }).key).toBe('Failed');
    expect(getPaymentStatusMeta({ paymentStatus: 'Expired' }).key).toBe('Expired');
    expect(getPaymentStatusMeta({ paymentStatus: 'Refunded' }).key).toBe('Refunded');
    expect(getPaymentStatusMeta({ paymentStatus: 'Pending', status: 'Cancelled' }).key).toBe('Cancelled');
    expect(getPaymentStatusMeta({}).isPaid).toBe(false);
  });
});

describe('qrGenerator', () => {
  it('generates a check-in verification URL and non-empty inline SVG QR code', async () => {
    const ticket = { ticketId: 'EVL-604144', eventTitle: 'Qawali Night' };
    expect(getTicketVerifyUrl(ticket)).toContain('/verify/EVL-604144');

    const svg = await generateTicketQrSvg(ticket);
    expect(svg).toContain('<svg');
    expect(svg).toContain('width="156"');
    expect(svg).toContain('<path');
  });
});

describe('formatTicketSeatsSummary', () => {
  it('shows only ticket count for categorized events with synthetic pass labels', () => {
    expect(
      formatTicketSeatsSummary({
        seats: [{ label: '1 Ticket Pass' }],
        seatCount: 1,
      })
    ).toBe('1 Ticket');

    expect(
      formatTicketSeatsSummary({
        seats: [{ label: 'General Admission' }],
        quantity: 3,
      })
    ).toBe('3 Tickets');
  });

  it('shows comma-separated seat numbers in brackets for seat-mapped events', () => {
    expect(
      formatTicketSeatsSummary({
        seats: [{ label: 'A-12' }, { label: 'A-13' }],
      })
    ).toBe('2 Tickets (A-12, A-13)');
  });
});
