import React from 'react';

export interface InputProps extends React.InputHTMLAttributes<HTMLInputElement> {
  label?: string;
  error?: string;
}

export function Input({
  label,
  error,
  id,
  className = '',
  ...props
}: InputProps) {
  return (
    <div className="w-full">
      {label && (
        <label htmlFor={id} className="block text-xs font-semibold text-slate-300 mb-1.5">
          {label}
        </label>
      )}
      <input
        id={id}
        className={`w-full px-3.5 py-2.5 bg-surface-canvas/70 border border-white/15 rounded-xl text-sm text-slate-100 placeholder:text-slate-500 transition-colors focus:outline-none focus:border-brand-primary-light focus:ring-2 focus:ring-brand-primary-light/25 ${error ? 'border-red-500/70' : ''} ${className}`.trim()}
        {...props}
      />
      {error && <p className="mt-1 text-xs text-red-400">{error}</p>}
    </div>
  );
}
