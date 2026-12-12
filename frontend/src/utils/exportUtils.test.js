import { describe, it, expect } from 'vitest';
import { sanitizeCsvCell } from './exportUtils';
import { getPaymentStatusMeta } from '../components/admin/AdminBookingsTab';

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
