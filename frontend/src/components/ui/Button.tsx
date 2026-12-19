import React from 'react';

const VARIANT_CLASSES = {
  primary:
    'bg-brand-primary hover:bg-brand-primary-hover text-white border border-brand-primary-light/30 shadow-sm',
  secondary:
    'bg-surface-card hover:bg-brand-deep/70 text-slate-100 border border-white/10 hover:border-brand-primary-light/40',
  ghost:
    'bg-transparent hover:bg-white/5 text-slate-300 hover:text-white border border-transparent',
  danger:
    'bg-red-500/15 hover:bg-red-500/25 text-red-300 border border-red-500/35',
  gold:
    'bg-brand-gold/20 hover:bg-brand-gold/30 text-amber-200 border border-brand-gold/45',
};

const SIZE_CLASSES = {
  sm: 'px-3 py-1.5 text-xs rounded-lg gap-1.5',
  md: 'px-4 py-2.5 text-sm rounded-xl gap-2',
  lg: 'px-6 py-3 text-base rounded-xl gap-2',
};

export interface ButtonProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: keyof typeof VARIANT_CLASSES;
  size?: keyof typeof SIZE_CLASSES;
}

export function Button({
  variant = 'primary',
  size = 'md',
  className = '',
  type = 'button',
  children,
  ...props
}: ButtonProps) {
  return (
    <button
      type={type}
      className={`inline-flex items-center justify-center font-semibold transition-all duration-200 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-primary-light/70 ${VARIANT_CLASSES[variant]} ${SIZE_CLASSES[size]} ${className}`.trim()}
      {...props}
    >
      {children}
    </button>
  );
}
