import { getStoredToken, setStoredSession, clearStoredSession } from '../utils/auth';

const rawBackend = (import.meta.env.VITE_BACKEND_URL || '').trim().replace(/\/+$/, '');
const rawApiUrl = (import.meta.env.VITE_API_URL || '').trim().replace(/\/+$/, '');

// Resolved backend URL (root without trailing slash or /api)
// Used for SignalR hub connections, static asset URLs, etc.
export const BACKEND_URL = (() => {
  if (rawBackend) return rawBackend;
  if (rawApiUrl) return rawApiUrl.replace(/\/api\/?$/, '');
  return '';
})();

// Resolved API base URL (with /api)
// Used for all REST API endpoints
export const BASE_URL = (() => {
  if (rawApiUrl) return rawApiUrl;
  if (BACKEND_URL) return `${BACKEND_URL}/api`;
  return '/api';
})();

export const SERVER_BASE = BACKEND_URL || BASE_URL.replace(/\/api\/?$/, '');

const isTunnelBackend =
  (BACKEND_URL && (BACKEND_URL.includes('ngrok') || BACKEND_URL.includes('localtunnel'))) ||
  (BASE_URL && (BASE_URL.includes('ngrok') || BASE_URL.includes('localtunnel')));

export function getOrganizerImageUrl(logoUrl) {
  if (!logoUrl) return '';
  if ((logoUrl.startsWith('http://') || logoUrl.startsWith('https://')) && !logoUrl.includes('localhost') && !logoUrl.includes('ngrok') && !logoUrl.includes('localtunnel')) return logoUrl;
  const fileName = logoUrl.split('/').pop().split('\\').pop();
  return `${SERVER_BASE}/assets/images/organizers/${fileName}`;
}

export function getEventImageUrl(bannerUrl) {
  if (!bannerUrl) return 'https://images.unsplash.com/photo-1514525253161-7a46d19cd819?w=1200&h=500&fit=crop';
  if ((bannerUrl.startsWith('http://') || bannerUrl.startsWith('https://')) && !bannerUrl.includes('localhost') && !bannerUrl.includes('ngrok') && !bannerUrl.includes('localtunnel')) return bannerUrl;
  const fileName = bannerUrl.split('/').pop().split('\\').pop();
  return `${SERVER_BASE}/assets/images/events/${fileName}`;
}

export function getUserImageUrl(imageUrl) {
  if (!imageUrl) return '';
  if (imageUrl.startsWith('data:') || imageUrl.startsWith('blob:')) return imageUrl;
  if ((imageUrl.startsWith('http://') || imageUrl.startsWith('https://')) && !imageUrl.includes('localhost') && !imageUrl.includes('ngrok') && !imageUrl.includes('localtunnel')) return imageUrl;
  if (imageUrl.startsWith('/assets/')) return `${SERVER_BASE}${imageUrl}`;
  const fileName = imageUrl.split('/').pop().split('\\').pop();
  return `${SERVER_BASE}/assets/images/users/${fileName}`;
}

export function getPaymentSlipUrl(slipUrl) {
  if (!slipUrl) return '';
  if ((slipUrl.startsWith('http://') || slipUrl.startsWith('https://')) && !slipUrl.includes('localhost') && !slipUrl.includes('ngrok') && !slipUrl.includes('localtunnel')) return slipUrl;
  const fileName = slipUrl.split('/').pop().split('\\').pop();
  return `${SERVER_BASE}/assets/images/slips/${fileName}`;
}

export function getQrCodeImageUrl(qrUrl) {
  if (!qrUrl) return '';
  if (qrUrl.startsWith('data:image/') || qrUrl.startsWith('blob:')) return qrUrl;
  if ((qrUrl.startsWith('http://') || qrUrl.startsWith('https://')) && !qrUrl.includes('localhost') && !qrUrl.includes('ngrok') && !qrUrl.includes('localtunnel')) return qrUrl;
  if (qrUrl.startsWith('/assets/')) return `${SERVER_BASE}${qrUrl}`;
  const fileName = qrUrl.split('/').pop().split('\\').pop();
  return `${SERVER_BASE}/assets/images/qr_codes/${fileName}`;
}

async function request(endpoint, options = {}) {
  const token = getStoredToken();

  const headers = {
    'Content-Type': 'application/json',
    'Accept': 'application/json',
    // Tunnel headers are only needed in local dev when routing through ngrok / localtunnel.
    // In production (isProductionDomain) these are unnecessary noise — omit them.
    ...(isTunnelBackend ? { 'ngrok-skip-browser-warning': 'true', 'bypass-tunnel-reminder': 'true' } : {}),
    ...(options.headers || {})
  };

  if (token) {
    headers['Authorization'] = `Bearer ${token}`;
  }

  const config = {
    ...options,
    headers
  };

  const response = await fetch(`${BASE_URL}${endpoint}`, config);

  if (!response.ok) {
    // If token is invalid or expired (401), cleanly clear session cache and notify app
    if (response.status === 401 && !endpoint.includes('/auth/login')) {
      clearStoredSession();
      if (typeof window !== 'undefined') {
        window.dispatchEvent(new CustomEvent('eventland:auth-expired'));
      }
    }

    let errorText = 'API Request Failed';
    let parsedData = null;
    try {
      const rawText = await response.text();
      try {
        const errJson = JSON.parse(rawText);
        parsedData = errJson;
        if (errJson.errors && typeof errJson.errors === 'object') {
          const errorMessages = Object.entries(errJson.errors)
            .map(([field, msgs]) => `${field}: ${Array.isArray(msgs) ? msgs.join(', ') : msgs}`)
            .join(' | ');
          errorText = errorMessages || errJson.title || errorText;
        } else {
          errorText = errJson.message || errJson.title || (typeof errJson === 'string' ? errJson : rawText);
        }
      } catch {
        errorText = rawText || `Error ${response.status}`;
      }
    } catch {
      errorText = `Error ${response.status}: ${response.statusText}`;
    }
    const apiError = new Error(errorText || `Error ${response.status}`);
    apiError.status = response.status;
    apiError.data = parsedData;
    apiError.payload = parsedData;
    throw apiError;
  }

  if (response.status === 204) return true;

  const contentType = response.headers.get('content-type') || '';
  if (contentType.includes('text/html')) {
    throw new Error('API server returned HTML instead of JSON. Ensure VITE_BACKEND_URL and VITE_API_URL in .env point to your active backend.');
  }

  return await response.json();
}

// --- Auth API ---
export const authApi = {
  login: async (email, password, captchaToken = null) => {
    const headers = captchaToken ? { 'X-Captcha-Token': captchaToken } : {};
    const data = await request('/auth/login', {
      method: 'POST',
      headers,
      body: JSON.stringify({ email, password, captchaToken })
    });
    if (data.token) {
      setStoredSession(data.token, data.user);
    }
    return data;
  },
  register: async (fullName, email, password, phoneNumber = null, countryId = null, captchaToken = null) => {
    const headers = captchaToken ? { 'X-Captcha-Token': captchaToken } : {};
    const data = await request('/auth/register', {
      method: 'POST',
      headers,
      body: JSON.stringify({ fullName, email, password, phoneNumber, countryId, captchaToken })
    });
    if (data.token) {
      setStoredSession(data.token, data.user);
    }
    return data;
  },
  getMe: async () => request('/auth/me'),
  changePassword: async (oldPassword, newPassword) => request('/auth/change-password', {
    method: 'POST',
    body: JSON.stringify({ oldPassword, newPassword })
  }),
  forgotPassword: async (email, captchaToken = null) => {
    const headers = captchaToken ? { 'X-Captcha-Token': captchaToken } : {};
    return request('/auth/forgot-password', {
      method: 'POST',
      headers,
      body: JSON.stringify({ email, captchaToken })
    });
  },
  resetPassword: async (email, resetToken, newPassword) => request('/auth/reset-password', {
    method: 'POST',
    body: JSON.stringify({ email, resetToken, newPassword })
  }),
  googleAuth: async (idToken) => {
    const data = await request('/auth/google', {
      method: 'POST',
      body: JSON.stringify({ idToken })
    });
    if (data.token) {
      setStoredSession(data.token, data.user);
    }
    return data;
  },
  facebookAuth: async (accessToken) => {
    const data = await request('/auth/facebook', {
      method: 'POST',
      body: JSON.stringify({ accessToken })
    });
    if (data.token) {
      setStoredSession(data.token, data.user);
    }
    return data;
  }
};

// --- Public Events API ---
export const eventsApi = {
  getEvents: async (params = {}) => {
    const query = new URLSearchParams();
    if (params.category && params.category !== 'All') query.append('category', params.category);
    if (params.city && params.city !== 'All Cities') query.append('city', params.city);
    if (params.search) query.append('search', params.search);
    if (params.tag) query.append('tag', params.tag);
    if (params.pageNumber) query.append('pageNumber', params.pageNumber);
    if (params.pageSize) query.append('pageSize', params.pageSize);

    const queryString = query.toString();
    return request(`/events${queryString ? `?${queryString}` : ''}`);
  },
  getEventById: async (identifier) => request(`/events/${encodeURIComponent(identifier)}`)
};

export function toEventSlug(event) {
  if (!event) return '';
  const rawTitle = typeof event === 'object' ? (event.title || event.name || '') : String(event);
  const rawId = typeof event === 'object' ? event.id : event;

  const cleanTitle = String(rawTitle)
    .toLowerCase()
    .trim()
    .replace(/[^a-z0-9\s-]/g, '')
    .replace(/\s+/g, '-')
    .replace(/-+/g, '-')
    .replace(/^-|-$/g, '');

  if (!cleanTitle) {
    return rawId ? `event-${rawId}` : '';
  }

  return cleanTitle;
}

// --- Public Artists API ---
export const artistsApi = {
  getArtists: async (params = {}) => {
    const query = new URLSearchParams();
    if (params.featured !== undefined) query.append('featured', params.featured);
    if (params.pageNumber) query.append('pageNumber', params.pageNumber);
    if (params.pageSize) query.append('pageSize', params.pageSize);

    const queryString = query.toString();
    return request(`/artists${queryString ? `?${queryString}` : ''}`);
  },
  getArtistById: async (id) => request(`/artists/${id}`)
};

// --- Public Bookings API ---
export const bookingsApi = {
  createBooking: async (dto, captchaToken = null) => {
    const effectiveToken = dto?.captchaToken || captchaToken;
    const headers = effectiveToken ? { 'X-Captcha-Token': effectiveToken } : {};
    return request('/bookings', {
      method: 'POST',
      headers,
      body: JSON.stringify({ ...dto, captchaToken: effectiveToken })
    });
  },
  getBookingById: async (id) => request(`/bookings/${id}`),
  getBookingByRef: async (ref) => request(`/bookings/ref/${ref}`),
  getBookingsByEmail: async (email, pageNumber = 1, pageSize = 10) => request(`/bookings/user/${encodeURIComponent(email)}?pageNumber=${pageNumber}&pageSize=${pageSize}`),
  submitPaymentProof: async (id, dto) => request(`/bookings/${id}/submit-proof`, {
    method: 'POST',
    body: JSON.stringify(dto)
  }),
  confirmBankPayment: async (id, dto = {}) => request(`/bookings/${id}/confirm-bank-payment`, {
    method: 'POST',
    body: JSON.stringify(dto)
  }),
  rejectBankPayment: async (id, dto = {}) => request(`/bookings/${id}/reject-bank-payment`, {
    method: 'POST',
    body: JSON.stringify(dto)
  })
};

// --- Seat Hold API ---
export const seatHoldApi = {
  holdSeats: async (eventId, seatIds, customerEmail, eventShowId = null) => request('/seatHold/hold', {
    method: 'POST',
    body: JSON.stringify({ eventId, seatIds, customerEmail, eventShowId })
  }),
  releaseSeats: async (eventId, seatIds, eventShowId = null) => request('/seatHold/release', {
    method: 'POST',
    body: JSON.stringify({ eventId, seatIds, eventShowId })
  }),
  getHeldSeats: async (eventId, showId = null) => request(`/seatHold/event/${eventId}${showId ? `?showId=${showId}` : ''}`)
};

// --- Admin API Suite ---
export const adminApi = {
  events: {
    getAll: async (pageNumber = 1, pageSize = 10) => request(`/admin/events?pageNumber=${pageNumber}&pageSize=${pageSize}`),
    getById: async (id) => request(`/admin/events/${id}`),
    create: async (dto) => request('/admin/events', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/events/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/events/${id}`, { method: 'DELETE' }),
    toggleClose: async (id, isClosed = true) => request(`/admin/events/${id}/close?isClosed=${isClosed}`, { method: 'PATCH' }),
    expire: async (id) => request(`/admin/events/${id}/expire`, { method: 'POST' })
  },
  eventShows: {
    getAll: async (eventId = null) => {
      const query = new URLSearchParams();
      if (eventId) query.append('eventId', eventId);
      const qStr = query.toString() ? `?${query.toString()}` : '';
      return request(`/admin/event-shows${qStr}`);
    },
    getById: async (id) => request(`/admin/event-shows/${id}`),
    create: async (dto) => request('/admin/event-shows', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/event-shows/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/event-shows/${id}`, { method: 'DELETE' }),
    toggleClose: async (id, isClosed = true) => request(`/admin/event-shows/${id}/close?isClosed=${isClosed}`, { method: 'PATCH' }),
    expire: async (id) => request(`/admin/event-shows/${id}/expire`, { method: 'POST' })
  },
  organizers: {
    getAll: async () => request('/admin/organizers'),
    getById: async (id) => request(`/admin/organizers/${id}`),
    create: async (dto) => request('/admin/organizers', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/organizers/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/organizers/${id}`, { method: 'DELETE' })
  },
  ticketTiers: {
    getAll: async (eventId = null, eventShowId = null) => {
      const query = new URLSearchParams();
      if (eventId) query.append('eventId', eventId);
      if (eventShowId) query.append('eventShowId', eventShowId);
      const qs = query.toString();
      return request(`/admin/ticket-tiers${qs ? `?${qs}` : ''}`);
    },
    create: async (dto) => request('/admin/ticket-tiers', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/ticket-tiers/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    batchSave: async (dto) => request('/admin/ticket-tiers/batch', { method: 'POST', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/ticket-tiers/${id}`, { method: 'DELETE' }),
    updateStatus: async (id, status) => request(`/admin/ticket-tiers/${id}/status?status=${encodeURIComponent(status)}`, { method: 'PATCH' }),
    expire: async (id) => request(`/admin/ticket-tiers/${id}/expire`, { method: 'POST' })
  },
  seatingZones: {
    create: async (dto) => request('/admin/seating-zones', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/seating-zones/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/seating-zones/${id}`, { method: 'DELETE' })
  },
  bookings: {
    getAll: async (pageNumber = 1, pageSize = 10, eventId = null, search = null, { paymentStatus = null, paidOnly = false } = {}) => {
      const query = new URLSearchParams({ pageNumber, pageSize });
      if (eventId) query.append('eventId', eventId);
      if (search) query.append('search', search);
      if (paymentStatus && paymentStatus !== 'All') query.append('paymentStatus', paymentStatus);
      if (paidOnly) query.append('paidOnly', 'true');
      return request(`/admin/bookings?${query.toString()}`);
    },
    exportCsv: async ({ eventId = null, search = null, paymentStatus = null, paidOnly = false } = {}) => {
      const query = new URLSearchParams();
      if (eventId) query.append('eventId', eventId);
      if (search) query.append('search', search);
      if (paymentStatus && paymentStatus !== 'All') query.append('paymentStatus', paymentStatus);
      if (paidOnly) query.append('paidOnly', 'true');
      const qs = query.toString();
      const token = getStoredToken();
      const headers = {};
      if (token) headers.Authorization = `Bearer ${token}`;
      const res = await fetch(`${BASE_URL}/admin/bookings/export${qs ? `?${qs}` : ''}`, { headers });
      if (!res.ok) throw new Error(`Export failed with status ${res.status}`);
      return res.blob();
    },
    getById: async (id) => request(`/admin/bookings/${id}`),
    updateStatus: async (id, status, paymentStatus) => request(`/admin/bookings/${id}/status`, {
      method: 'PUT',
      body: JSON.stringify({ status, paymentStatus })
    }),
    delete: async (id) => request(`/admin/bookings/${id}`, { method: 'DELETE' })
  },
  artists: {
    getAll: async (pageNumber = 1, pageSize = 10) => request(`/admin/artists?pageNumber=${pageNumber}&pageSize=${pageSize}`),
    getById: async (id) => request(`/admin/artists/${id}`),
    create: async (dto) => request('/admin/artists', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/artists/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/artists/${id}`, { method: 'DELETE' })
  },
  tags: {
    getAll: async () => request('/admin/tags'),
    create: async (dto) => request('/admin/tags', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/tags/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/tags/${id}`, { method: 'DELETE' })
  },
  users: {
    getAll: async (pageNumber = 1, pageSize = 10) => request(`/admin/users?pageNumber=${pageNumber}&pageSize=${pageSize}`),
    getById: async (id) => request(`/admin/users/${id}`),
    create: async (dto) => request('/admin/users', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/users/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/users/${id}`, { method: 'DELETE' })
  },
  roles: {
    getAll: async () => request('/admin/roles'),
    create: async (dto) => request('/admin/roles', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/roles/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/roles/${id}`, { method: 'DELETE' })
  },
  auditoriumLayouts: {
    getAll: async () => request('/admin/auditorium-layouts'),
    getById: async (id) => request(`/admin/auditorium-layouts/${id}`),
    create: async (dto) => request('/admin/auditorium-layouts', { method: 'POST', body: JSON.stringify(dto) }),
    update: async (id, dto) => request(`/admin/auditorium-layouts/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
    delete: async (id) => request(`/admin/auditorium-layouts/${id}`, { method: 'DELETE' })
  }
};

// --- Public Auditorium Layouts API ---
export const auditoriumLayoutsApi = {
  getAll: async () => request('/auditorium-layouts'),
  getById: async (id) => request(`/auditorium-layouts/${id}`)
};

// --- Public Locations & Admin Locations API ---
export const locationsApi = {
  getCountries: async () => request('/countries'),
  createCountry: async (dto) => request('/countries', { method: 'POST', body: JSON.stringify(dto) }),
  updateCountry: async (id, dto) => request(`/countries/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  deleteCountry: async (id) => request(`/countries/${id}`, { method: 'DELETE' }),

  getCities: async (countryId = null) => request(`/cities${countryId ? `?countryId=${countryId}` : ''}`),
  createCity: async (dto) => request('/cities', { method: 'POST', body: JSON.stringify(dto) }),
  updateCity: async (id, dto) => request(`/cities/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  deleteCity: async (id) => request(`/cities/${id}`, { method: 'DELETE' }),

  getVenues: async (cityId = null) => request(`/venues${cityId ? `?cityId=${cityId}` : ''}`),
  createVenue: async (dto) => request('/venues', { method: 'POST', body: JSON.stringify(dto) }),
  updateVenue: async (id, dto) => request(`/venues/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  deleteVenue: async (id) => request(`/venues/${id}`, { method: 'DELETE' }),

  getAuditoriums: async () => request('/auditorium-layouts'),
  getAuditoriumById: async (id) => request(`/auditorium-layouts/${id}`),
  createAuditorium: async (dto) => request('/admin/auditorium-layouts', { method: 'POST', body: JSON.stringify(dto) }),
  updateAuditorium: async (id, dto) => request(`/admin/auditorium-layouts/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  deleteAuditorium: async (id) => request(`/admin/auditorium-layouts/${id}`, { method: 'DELETE' })
};

// --- Public Tags API ---
export const tagsApi = {
  getAll: async () => request('/tags')
};

// --- Payments & Refunds API (PayPro Gateway Integration) ---
export const paymentsApi = {
  getMethods: async (subtotal = 0) => request(`/payments/methods?subtotal=${subtotal}`),
  calculateQuote: async (subtotal, paymentMethod = 'easypaisa_jazzcash') => request('/payments/quote', {
    method: 'POST',
    body: JSON.stringify({ subtotal, paymentMethod })
  }),
  createPayment: async (bookingRef, paymentMethod = 'paypro', returnUrl = window.location.href) => request('/payments/create', {
    method: 'POST',
    body: JSON.stringify({ bookingRef, paymentMethod, returnUrl })
  }),
  getStatus: async (bookingRef) => request(`/payments/status/${bookingRef}`),
  getPaymentStatusById: async (paymentId) => request(`/payments/${paymentId}/status`),
  processRefund: async (dto) => request('/payments/refund', { method: 'POST', body: JSON.stringify(dto) })
};

// --- File & Image Upload API ---
export const uploadApi = {
  uploadFile: async (file, type = 'events', name = null, id = null) => {
    const ext = file.name ? file.name.split('.').pop().toLowerCase() : '';
    if (!['webp', 'jpg', 'jpeg', 'png'].includes(ext)) {
      throw new Error(`Unsupported file extension .${ext}. Only webp, jpg, and png images are allowed.`);
    }

    const formData = new FormData();
    formData.append('file', file);
    // Use canonical getStoredToken() so the storage key is managed in one place (utils/auth.js)
    const token = getStoredToken();
    const headers = {
      ...(isTunnelBackend ? { 'ngrok-skip-browser-warning': 'true' } : {})
    };
    if (token) headers['Authorization'] = `Bearer ${token}`;

    const query = new URLSearchParams({ type });
    if (name) query.append('name', name);
    if (id) query.append('id', id);

    const response = await fetch(`${BASE_URL}/upload?${query.toString()}`, {
      method: 'POST',
      headers,
      body: formData
    });

    if (!response.ok) {
      let errText = 'Upload failed';
      try {
        const json = await response.json();
        errText = json.message || errText;
      } catch {
        // Ignore malformed non-JSON responses and fall back to the base error.
      }
      throw new Error(errText);
    }
    return await response.json();
  }
};

// --- FAQs & Footer APIs ---
export const faqsApi = {
  getAll: async () => request('/faqs'),
  adminGetAll: async () => request('/admin/faqs'),
  create: async (dto) => request('/admin/faqs', { method: 'POST', body: JSON.stringify(dto) }),
  update: async (id, dto) => request(`/admin/faqs/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  delete: async (id) => request(`/admin/faqs/${id}`, { method: 'DELETE' })
};

export const footerApi = {
  get: async () => request('/footer'),
  update: async (dto) => request('/footer', { method: 'PUT', body: JSON.stringify(dto) })
};

// --- Bank Accounts API (Public & Super Admin) ---
export const bankAccountsApi = {
  getActive: async () => request('/bank-accounts/active'),
  adminGetAll: async () => request('/admin/bank-accounts'),
  adminGetById: async (id) => request(`/admin/bank-accounts/${id}`),
  adminCreate: async (dto) => request('/admin/bank-accounts', { method: 'POST', body: JSON.stringify(dto) }),
  adminUpdate: async (id, dto) => request(`/admin/bank-accounts/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  adminDelete: async (id) => request(`/admin/bank-accounts/${id}`, { method: 'DELETE' }),
  adminToggleActive: async (id) => request(`/admin/bank-accounts/${id}/toggle-active`, { method: 'PUT' }),
  adminToggleEnabled: async (id) => request(`/admin/bank-accounts/${id}/toggle-enabled`, { method: 'PUT' })
};

// --- Platform Fees API (Admin & SuperAdmin) ---
export const platformFeeApi = {
  getAll: async () => request('/admin/platform-fees'),
  getById: async (id) => request(`/admin/platform-fees/${id}`),
  create: async (dto) => request('/admin/platform-fees', { method: 'POST', body: JSON.stringify(dto) }),
  update: async (id, dto) => request(`/admin/platform-fees/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  toggle: async (id) => request(`/admin/platform-fees/${id}/toggle`, { method: 'PATCH' }),
  delete: async (id) => request(`/admin/platform-fees/${id}`, { method: 'DELETE' }),
  preview: async (subtotal) => request('/admin/platform-fees/preview', { method: 'POST', body: JSON.stringify({ subtotal }) })
};

// --- Venue Gate Ticket Validation & Check-In API (Admin & SuperAdmin only) ---
export const gateApi = {
  validate: async ({ ticketCode, eventId = null, eventShowId = null, checkIn = true, gateName = null }) =>
    request('/gate/validate', {
      method: 'POST',
      body: JSON.stringify({ ticketCode, eventId, eventShowId, checkIn, gateName })
    }),
  getStats: async (eventId) => request(`/gate/stats/${eventId}`),
  reset: async ({ ticketCode, reason = null }) =>
    request('/gate/reset', {
      method: 'POST',
      body: JSON.stringify({ ticketCode, reason })
    })
};

// --- Phone Number Dialing Code Helpers ---
export const formatPhoneNumberOnSubmit = (rawPhone, dialingCode = '+92') => {
  if (!rawPhone || !String(rawPhone).trim()) return null;

  const rawStr = String(rawPhone).trim();
  // Extract all digits
  let digits = rawStr.replace(/\D/g, '');
  if (!digits) return null;

  // Extract dialing code digits (e.g. "+92" -> "92")
  const prefixDigits = (dialingCode ? String(dialingCode) : '+92').replace(/\D/g, '') || '92';

  // If user typed domestic leading 0 (e.g. "0331..."), strip it
  if (digits.startsWith('0')) {
    digits = digits.substring(1);
  }

  // If user included the country code in the input digits (e.g. "92331..."), strip to isolate national number
  if (digits.startsWith(prefixDigits) && digits.length > prefixDigits.length + 5) {
    digits = digits.substring(prefixDigits.length);
  }

  return `+${prefixDigits}${digits}`;
};

export const splitPhoneNumberForEdit = (fullPhone, countryList = [], countryId = null) => {
  if (!fullPhone) return { dialingCode: '+92', nationalNumber: '', countryId: countryId || 1 };

  let clean = String(fullPhone).trim();
  let foundCountry = countryList.find(c => c.id === countryId);
  let dialingCode = foundCountry?.dialingCode || '+92';

  if (!foundCountry) {
    foundCountry = countryList.find(c => c.dialingCode && clean.startsWith(c.dialingCode));
    if (foundCountry) {
      dialingCode = foundCountry.dialingCode;
    }
  }

  if (dialingCode && clean.startsWith(dialingCode)) {
    clean = clean.slice(dialingCode.length).trim();
  }

  // Remove any remaining spaces, dashes, or non-digits for clean input display
  clean = clean.replace(/\D/g, '');

  return {
    dialingCode,
    nationalNumber: clean,
    countryId: foundCountry?.id || countryId || 1
  };
};
export const captchaApi = {
  getConfig: async () => request('/captcha/config'),
  verifyToken: async (token) => request('/captcha/verify', { method: 'POST', body: JSON.stringify({ token }) })
};

