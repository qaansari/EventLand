import React, { useState, useEffect } from 'react';
import { ChevronDown, Send, Phone, Mail, RefreshCw } from 'lucide-react';
import { useToast } from '../context/ToastContext';
import { footerApi } from '../services/api';
import { getStoredCaptchaToken } from '../utils/captcha';
import CloudflareTurnstile from './CloudflareTurnstile';

export default function Footer({ onSelectCity, onNavigatePrivacyPolicy }) {
  const { showSuccess } = useToast();
  const [openFaq, setOpenFaq] = useState(null);
  const [newsletterEmail, setNewsletterEmail] = useState('');
  const [newsletterCaptcha, setNewsletterCaptcha] = useState(() => getStoredCaptchaToken());
  const [subscribedToast, setSubscribedToast] = useState(false);
  const [isSubscribing, setIsSubscribing] = useState(false);

  // Dynamic state loaded from Database/API
  const [footerData, setFooterData] = useState({
    brandName: 'Event Land',
    tagline: 'Event Land is a single, user-friendly platform linking fans, artists, and organizers for concerts, comedy nights, and live cultural experiences.',
    phone: '+92 307 9353185',
    email: 'support@eventland.pk',
    copyrightText: '© 2026 Event Land Pakistan. All rights reserved.',
    privacyPolicyUrl: '#',
    termsOfServiceUrl: '#',
    organizerSupportUrl: '#',
    faqs: [
      {
        q: 'How do I book tickets on Event Land?',
        a: 'Browse events on Event Land, select your desired city and ticket tier or interactive seat, and pay securely via JazzCash, EasyPaisa, bank transfer, or card. Your official digital E-Ticket with QR code is generated instantly.'
      },
      {
        q: "What is Event Land's refund policy?",
        a: 'Tickets are non-refundable unless an event is cancelled or rescheduled. If an event is cancelled, full refunds are issued within 5 business days.'
      },
      {
        q: 'Which major Pakistani cities are covered?',
        a: 'Event Land features live concerts, comedy shows, bazaars, and theatre across Karachi, Lahore, Islamabad, Rawalpindi, Multan, Faisalabad, and Hyderabad.'
      },
      {
        q: 'Can I list my own event and sell tickets?',
        a: "Yes! Event organizers can list their event using our instant 'List Your Event' portal, set ticket tiers, and start selling tickets to audiences across Pakistan immediately."
      }
    ],
    majorCities: ['Karachi', 'Lahore', 'Islamabad', 'Rawalpindi', 'Multan', 'Faisalabad']
  });

  useEffect(() => {
    let isMounted = true;

    const loadFooterData = () => {
      footerApi.get()
        .then((data) => {
          if (isMounted && data) {
            setFooterData((prev) => ({
              ...prev,
              brandName: data.brandName || prev.brandName,
              tagline: data.tagline || prev.tagline,
              phone: data.phone || prev.phone,
              email: data.email || prev.email,
              copyrightText: data.copyrightText || prev.copyrightText,
              privacyPolicyUrl: data.privacyPolicyUrl || prev.privacyPolicyUrl,
              termsOfServiceUrl: data.termsOfServiceUrl || prev.termsOfServiceUrl,
              organizerSupportUrl: data.organizerSupportUrl || prev.organizerSupportUrl,
              faqs: data.faqs && data.faqs.length > 0 ? data.faqs : prev.faqs,
              majorCities: data.majorCities && data.majorCities.length > 0 ? data.majorCities : prev.majorCities
            }));
          }
        })
        .catch((err) => {
          console.warn('Using fallback footer data. Backend fetch note:', err.message);
        });
    };

    loadFooterData();

    const handleFaqsUpdated = (e) => {
      if (e?.detail?.faqs && Array.isArray(e.detail.faqs)) {
        setFooterData((prev) => ({
          ...prev,
          faqs: e.detail.faqs
        }));
      } else {
        loadFooterData();
      }
    };

    window.addEventListener('faqs-updated', handleFaqsUpdated);
    window.addEventListener('footer-updated', loadFooterData);

    return () => {
      isMounted = false;
      window.removeEventListener('faqs-updated', handleFaqsUpdated);
      window.removeEventListener('footer-updated', loadFooterData);
    };
  }, []);

  useEffect(() => {
    const handleVerified = (e) => {
      if (e.detail?.token) setNewsletterCaptcha(e.detail.token);
    };
    const handleReset = () => {
      setNewsletterCaptcha('');
    };
    window.addEventListener('eventland:captcha-verified', handleVerified);
    window.addEventListener('eventland:captcha-reset', handleReset);
    return () => {
      window.removeEventListener('eventland:captcha-verified', handleVerified);
      window.removeEventListener('eventland:captcha-reset', handleReset);
    };
  }, []);

  const handleSubscribe = async (e) => {
    e.preventDefault();
    if (!newsletterEmail) return;
    setIsSubscribing(true);
    try {
      await new Promise((res) => setTimeout(res, 600));
      setSubscribedToast(true);
      showSuccess('Subscribed', `Subscribed ${newsletterEmail} to ${footerData.brandName} newsletter updates!`);
      setNewsletterEmail('');
      setTimeout(() => setSubscribedToast(false), 3000);
    } finally {
      setIsSubscribing(false);
    }
  };

  return (
    <footer className="bg-[#040a10] border-t border-brand-primary/30 shadow-[0_-10px_40px_rgba(0,0,0,0.5)] mt-18 pt-16 pb-10 text-slate-400">
      <div className="container">
        {/* FAQ Section Loaded From Database */}
        <div className="mb-14">
          <h2 className="text-2xl font-extrabold text-white mb-6 text-center">
            Frequently Asked Questions
          </h2>
          <div className="max-w-[800px] mx-auto flex flex-col gap-3">
            {footerData.faqs.map((faq, idx) => (
              <div
                key={faq.id || idx}
                className="bg-surface-elevated border border-brand-primary/20 rounded-xl overflow-hidden transition-colors hover:border-brand-primary/40"
              >
                <button
                  onClick={() => setOpenFaq(openFaq === idx ? null : idx)}
                  className="w-full px-5 py-4 flex justify-between items-center bg-transparent border-0 text-white font-bold text-[15px] text-left cursor-pointer"
                >
                  <span>{faq.q || faq.question}</span>
                  <ChevronDown
                    size={18}
                    className={`text-brand-primary-light shrink-0 transition-transform duration-200 ${openFaq === idx ? 'rotate-180' : ''}`}
                  />
                </button>
                {openFaq === idx && (
                  <div className="px-5 pb-5 text-slate-400 text-sm leading-relaxed">
                    {faq.a || faq.answer}
                  </div>
                )}
              </div>
            ))}
          </div>
        </div>

        {/* Footer Grid Loaded From Database */}
        <div className="footer-grid grid grid-cols-1 md:grid-cols-3 gap-10 pb-10 border-b border-white/10">
          {/* Brand (Untouched Icon) */}
          <div>
            <div className="flex items-center gap-3 mb-4">
              <img
                src="/logo-icon.png"
                alt="EventLand Icon"
                className="h-[38px] w-auto"
              />
              <span className="text-xl font-black text-white capitalize">
                Event <span className="text-brand-primary-light">Land</span>
              </span>
            </div>
            <p className="text-sm leading-relaxed mb-4 text-slate-400">
              {footerData.tagline}
            </p>
            <div className="text-xs text-slate-300 flex flex-col gap-1.5">
              {footerData.phone && (
                <div className="flex items-center gap-2">
                  <Phone size={14} className="text-brand-primary-light" /> {footerData.phone}
                </div>
              )}
              {footerData.email && (
                <div className="flex items-center gap-2">
                  <Mail size={14} className="text-brand-primary-light" /> {footerData.email}
                </div>
              )}
            </div>
          </div>

          {/* Quick Cities */}
          <div>
            <h4 className="text-white font-bold mb-4 text-sm uppercase tracking-wider">Major Cities</h4>
            <ul className="list-none flex flex-col gap-2 text-sm">
              {footerData.majorCities.map((city) => (
                <li key={city}>
                  <a
                    href="#explore"
                    onClick={(e) => {
                      e.preventDefault();
                      onSelectCity(city);
                    }}
                    className="text-slate-400 hover:text-brand-primary-light no-underline transition-colors"
                  >
                    Events in {city}
                  </a>
                </li>
              ))}
            </ul>
          </div>

          {/* Newsletter */}
          <div className="footer-newsletter">
            <h4 className="text-white font-bold mb-4 text-sm uppercase tracking-wider">Stay Updated</h4>
            <p className="text-xs mb-4 text-slate-400">
              Subscribe to receive instant alerts on upcoming concerts and early bird ticket drops.
            </p>
            <form onSubmit={handleSubscribe} className="flex flex-col gap-2">
              <div className="flex gap-2">
                <input
                  type="email"
                  placeholder="Enter your email"
                  value={newsletterEmail}
                  onChange={(e) => setNewsletterEmail(e.target.value)}
                  className="bg-surface-elevated border border-brand-primary/30 rounded-lg px-3 py-2 text-white text-xs outline-none flex-grow focus:border-brand-primary-light"
                />
                <button
                  type="submit"
                  disabled={isSubscribing}
                  className="btn btn-primary px-3.5 py-2 inline-flex items-center justify-center disabled:opacity-75"
                >
                  {isSubscribing ? <RefreshCw size={15} className="animate-spin" /> : <Send size={15} />}
                </button>
              </div>
              <CloudflareTurnstile
                action="newsletter"
                isolateState={true}
                onVerify={(token) => setNewsletterCaptcha(token)}
                onExpire={() => setNewsletterCaptcha('')}
                size="compact"
                style={{ margin: '0.4rem 0 0 0', width: '100%' }}
              />
            </form>
            {subscribedToast && (
              <span className="block text-brand-primary-light text-xs mt-2">
                Subscribed! You will receive upcoming event drops.
              </span>
            )}
          </div>
        </div>

        {/* Bottom Copyright */}
        <div className="footer-bottom pt-6 flex justify-between items-center flex-wrap gap-4 text-xs">
          <span>{footerData.copyrightText}</span>
          <div className="flex gap-5">
            <a
              href="/privacy"
              onClick={(e) => {
                if (onNavigatePrivacyPolicy) {
                  e.preventDefault();
                  onNavigatePrivacyPolicy();
                }
              }}
              className="text-slate-400 hover:text-brand-primary-light no-underline transition-colors"
            >
              Privacy Policy
            </a>
            <a href={footerData.termsOfServiceUrl || '#'} className="text-slate-400 hover:text-brand-primary-light no-underline transition-colors">
              Terms of Service
            </a>
            <a href={footerData.organizerSupportUrl || '#'} className="text-slate-400 hover:text-brand-primary-light no-underline transition-colors">
              Organizer Support
            </a>
          </div>
        </div>
      </div>
    </footer>
  );
}
