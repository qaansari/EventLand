import React from 'react';

const BADGE_VARIANTS = {
  brand: 'bg-brand-primary/15 text-brand-primary-light border-brand-primary-light/35',
  gold: 'bg-brand-gold/15 text-amber-300 border-brand-gold/40',
  success: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/35',
  warning: 'bg-amber-500/15 text-amber-300 border-amber-500/35',
  danger: 'bg-red-500/15 text-red-300 border-red-500/35',
  neutral: 'bg-slate-400/15 text-slate-300 border-slate-400/35',
};

export interface BadgeProps extends React.HTMLAttributes<HTMLSpanElement> {
  variant?: keyof typeof BADGE_VARIANTS;
}

export function Badge({
  variant = 'brand',
  className = '',
  children,
  ...props
}: BadgeProps) {
  return (
    <span
      className={`inline-flex items-center gap-1.5 px-2.5 py-1 rounded-md text-xs font-bold border tracking-wide ${BADGE_VARIANTS[variant]} ${className}`.trim()}
      {...props}
    >
      {children}
    </span>
  );
}
