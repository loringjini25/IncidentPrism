import type { ComponentProps } from 'react'

// Adapted from the shadcn/ui Card composition pattern.
export function Card({ className = '', ...props }: ComponentProps<'section'>) {
  return <section className={`rounded-2xl border border-border bg-card text-foreground ${className}`} {...props} />
}

export function CardHeader({ className = '', ...props }: ComponentProps<'header'>) {
  return <header className={`flex items-start gap-3.5 p-5 sm:p-6 ${className}`} {...props} />
}

export function CardTitle(props: ComponentProps<'h2'>) {
  return <h2 className="text-base font-semibold tracking-tight" {...props} />
}

export function CardContent({ className = '', ...props }: ComponentProps<'div'>) {
  return <div className={`px-5 pb-5 sm:px-6 sm:pb-6 ${className}`} {...props} />
}
