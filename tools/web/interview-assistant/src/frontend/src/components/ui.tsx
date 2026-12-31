import * as RD from "@radix-ui/react-dialog";
import { cva, type VariantProps } from "class-variance-authority";
import { clsx, type ClassValue } from "clsx";
import { X } from "lucide-react";
import { useState, type ButtonHTMLAttributes, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from "react";
import { twMerge } from "tailwind-merge";
import type { Tone } from "../lib/format";

export const cn = (...a: ClassValue[]) => twMerge(clsx(a));

const button = cva("inline-flex items-center justify-center gap-1.5 rounded border font-medium whitespace-nowrap transition-colors disabled:opacity-50 disabled:cursor-not-allowed", {
  variants: {
    look: {
      primary: "border-accent bg-accent text-accent-ink hover:brightness-110", plain: "border-line bg-panel text-ink hover:bg-raised",
      ghost: "border-transparent text-dim hover:bg-raised hover:text-ink", danger: "border-bad/50 bg-panel text-bad hover:bg-bad-soft",
    },
    size: { md: "px-3 py-1.5", sm: "px-2 py-1 text-[0.86rem]", icon: "p-1.5" },
  },
  defaultVariants: { look: "plain", size: "md" },
});
export function Button({ look, size, className, ...p }: ButtonHTMLAttributes<HTMLButtonElement> & VariantProps<typeof button>) {
  return <button type="button" className={cn(button({ look, size }), className)} {...p} />;
}
/** Asks once more in place before something is deleted. */
export function ConfirmButton({ label, question, onConfirm }: { label: ReactNode; question: string; onConfirm: () => void }) {
  const [asking, setAsking] = useState(false);
  if (!asking) return <Button look="danger" size="sm" onClick={() => setAsking(true)}>{label}</Button>;
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <span className="text-bad">{question}</span>
      <Button look="danger" size="sm" onClick={() => { setAsking(false); onConfirm(); }}>Delete</Button>
      <Button size="sm" onClick={() => setAsking(false)}>Keep</Button>
    </span>
  );
}
const field = "w-full rounded border border-line bg-panel px-2.5 py-1.5 text-ink placeholder:text-dim/80";
export const Input = ({ className, ...p }: InputHTMLAttributes<HTMLInputElement>) => <input className={cn(field, className)} {...p} />;
export const Textarea = ({ className, ...p }: TextareaHTMLAttributes<HTMLTextAreaElement>) => <textarea className={cn(field, "min-h-20 resize-y", className)} {...p} />;
export const Select = ({ className, ...p }: SelectHTMLAttributes<HTMLSelectElement>) => <select className={cn(field, className)} {...p} />;
export function Field({ label, hint, children, className }: { label: string; hint?: ReactNode; children: ReactNode; className?: string }) {
  return (
    <label className={cn("block space-y-1", className)}>
      <span className="font-medium">{label}</span>
      {children}
      {hint && <span className="block text-[0.86rem] text-dim">{hint}</span>}
    </label>
  );
}
export function Check({ label, hint, checked, onChange, disabled }: { label: ReactNode; hint?: ReactNode; checked: boolean; onChange: (v: boolean) => void; disabled?: boolean }) {
  return (
    <label className="flex items-start gap-2.5">
      <input type="checkbox" className="mt-1 size-4 accent-(--accent)" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      <span><span className="font-medium">{label}</span>{hint && <span className="block text-[0.86rem] text-dim">{hint}</span>}</span>
    </label>
  );
}
const TONES: Record<Tone, string> = { good: "bg-good-soft text-good", warn: "bg-warn-soft text-warn", bad: "bg-bad-soft text-bad", dim: "bg-raised text-dim", accent: "bg-accent-soft text-accent" };
export const Badge = ({ tone = "dim", className, children }: { tone?: Tone; className?: string; children: ReactNode }) => (
  <span className={cn("inline-block rounded px-1.5 py-0.5 text-[0.82rem] font-medium", TONES[tone], className)}>{children}</span>
);
export const Notice = ({ tone = "warn", children }: { tone?: Tone; children: ReactNode }) => <div role="status" className={cn("rounded px-3 py-2", TONES[tone])}>{children}</div>;
export const Card = ({ title, actions, children, className }: { title?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string }) => (
  <section className={cn("rounded-md border border-line bg-panel", className)}>
    {title && <header className="flex flex-wrap items-center justify-between gap-2 border-b border-line px-4 py-2.5"><h2 className="font-semibold">{title}</h2>{actions}</header>}
    <div className="space-y-3 p-4">{children}</div>
  </section>
);
export function Section({ title, count, open = true, children }: { title: string; count?: number | string; open?: boolean; children: ReactNode }) {
  return (
    <details open={open} className="border-b border-line last:border-b-0">
      <summary className="px-3 py-2 font-semibold select-none hover:bg-raised">{title}{count !== undefined && <span className="ml-1.5 font-normal text-dim">{count}</span>}</summary>
      <div className="space-y-2 px-3 pb-3">{children}</div>
    </details>
  );
}
export const Bullets = ({ items, className }: { items: string[]; className?: string }) => (items.length ? <ul className={cn("list-disc space-y-0.5 pl-4.5", className)}>{items.map((x, i) => <li key={i}>{x}</li>)}</ul> : null);
export const Empty = ({ children }: { children: ReactNode }) => <p className="text-dim">{children}</p>;
export function Dialog({ title, open, onClose, children }: { title: string; open: boolean; onClose: () => void; children: ReactNode }) {
  return (
    <RD.Root open={open} onOpenChange={(o) => !o && onClose()}>
      <RD.Portal>
        <RD.Overlay className="fixed inset-0 z-40 bg-black/45" />
        <RD.Content aria-describedby={undefined} className="fixed top-1/2 left-1/2 z-50 max-h-[88vh] w-[min(46rem,94vw)] -translate-x-1/2 -translate-y-1/2 overflow-y-auto rounded-lg border border-line bg-panel p-5 shadow-xl">
          <div className="mb-4 flex items-start justify-between gap-4">
            <RD.Title className="text-lg font-semibold">{title}</RD.Title>
            <RD.Close asChild><Button look="ghost" size="icon" aria-label="Close"><X className="size-4" /></Button></RD.Close>
          </div>
          {children}
        </RD.Content>
      </RD.Portal>
    </RD.Root>
  );
}
/** Comma or line separated list as text. Commits when the field loses focus. */
export function ListInput({ value, onChange, rows = 3 }: { value: string[]; onChange: (v: string[]) => void; rows?: number }) {
  const [t, setT] = useState(value.join("\n"));
  return <Textarea rows={rows} value={t} onChange={(e) => setT(e.target.value)} onBlur={() => onChange(t.split("\n").map((x) => x.trim()).filter(Boolean))} />;
}
export const Page = ({ title, sub, actions, children }: { title: ReactNode; sub?: ReactNode; actions?: ReactNode; children: ReactNode }) => (
  <main className="mx-auto w-full max-w-6xl space-y-4 px-5 py-6">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div><h1 className="text-xl font-semibold">{title}</h1>{sub && <p className="max-w-prose text-dim">{sub}</p>}</div>
      <div className="flex flex-wrap gap-2">{actions}</div>
    </div>
    {children}
  </main>
);
