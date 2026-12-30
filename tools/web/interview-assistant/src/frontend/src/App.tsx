import { useEffect, useState } from "react";
import { Button, cn, Notice, Select } from "./components/ui";
import { applyLook, attempt, useReference, useUI } from "./lib/store";
import { Banks } from "./pages/Banks";
import { Diagnostics } from "./pages/Diagnostics";
import { Home } from "./pages/Home";
import { Knowledge } from "./pages/Knowledge";
import { Live } from "./pages/Live";
import { NewInterview, Setup } from "./pages/Setup";
import { Review } from "./pages/Review";
import { Roles } from "./pages/Roles";
import { Settings } from "./pages/Settings";
import { Templates } from "./pages/Templates";

const NAV = [["", "Interviews"], ["banks", "Question banks"], ["roles", "Roles"], ["knowledge", "Knowledge"], ["templates", "Excel template"], ["settings", "Settings"], ["diagnostics", "Diagnostics"]];

function useRoute() {
  const read = () => location.hash.replace(/^#\/?/, "").split("/");
  const [r, set] = useState(read);
  useEffect(() => {
    const on = () => set(read());
    addEventListener("hashchange", on);
    return () => removeEventListener("hashchange", on);
  }, []);
  return r;
}
function Body({ route: [page, id, extra] }: { route: string[] }) {
  switch (page) {
    case "": return <Home />;
    case "new": return <NewInterview />;
    case "setup": return <Setup key={id} id={id} />;
    case "live": return <Live key={id} id={id} compact={extra === "compact"} />;
    case "review": return <Review key={id} id={id} />;
    case "banks": return <Banks />;
    case "roles": return <Roles />;
    case "knowledge": return <Knowledge />;
    case "templates": return <Templates />;
    case "settings": return <Settings />;
    case "diagnostics": return <Diagnostics />;
    default: return <div className="p-8"><Notice>This page does not exist. <a className="underline" href="#/">Go to the interviews</a></Notice></div>;
  }
}
export function App() {
  const route = useRoute();
  const { theme, font, setTheme, setFont, toasts, drop } = useUI();
  useEffect(() => {
    applyLook(document);
    const m = matchMedia("(prefers-color-scheme: dark)");
    const on = () => applyLook(document);
    m.addEventListener("change", on);
    void attempt(useReference.getState().load());
    return () => m.removeEventListener("change", on);
  }, []);
  const [page, id, extra] = route;
  const bare = page === "live" && extra === "compact";
  const active = ["new", "setup", "live", "review"].includes(page) ? "" : page;
  return (
    <div className="flex h-screen flex-col">
      {!bare && (
        <header className="flex flex-wrap items-center gap-x-4 gap-y-1 border-b border-line bg-panel px-4 py-1.5">
          <a href="#/" className="text-[1.05rem] font-bold text-accent">Interview Assistant</a>
          <nav className="flex flex-wrap gap-0.5">{NAV.map(([p, l]) => <a key={p} href={`#/${p}`} aria-current={active === p ? "page" : undefined} className={cn("rounded px-2 py-1 text-dim hover:bg-raised hover:text-ink", active === p && "font-semibold text-ink")}>{l}</a>)}</nav>
          {id && ["setup", "live", "review"].includes(page) && <nav aria-label="Interview" className="flex rounded border border-line">{[["setup", "Prepare"], ["live", "Live"], ["review", "Review"]].map(([p, l]) => <a key={p} href={`#/${p}/${id}`} aria-current={page === p ? "step" : undefined} className={cn("px-2.5 py-1", page === p ? "bg-accent text-accent-ink" : "hover:bg-raised")}>{l}</a>)}</nav>}
          <div className="ml-auto flex items-center gap-1">
            <Button look="ghost" size="sm" aria-label="Smaller text" onClick={() => setFont(font - 1)}>A−</Button><Button look="ghost" size="sm" aria-label="Larger text" onClick={() => setFont(font + 1)}>A+</Button>
            <Select aria-label="Theme" className="w-auto py-0.5" value={theme} onChange={(e) => setTheme(e.target.value as typeof theme)}><option value="system">System</option><option value="light">Light</option><option value="dark">Dark</option></Select>
          </div>
        </header>
      )}
      <div className="min-h-0 flex-1 overflow-y-auto"><Body route={route} /></div>
      <div className="fixed right-4 bottom-4 z-60 space-y-2" aria-live="polite">{toasts.map((t) => <button key={t.id} onClick={() => drop(t.id)} className={cn("block max-w-md rounded border px-3 py-2 text-left shadow-lg", t.bad ? "border-bad/40 bg-bad-soft text-bad" : "border-line bg-panel")}>{t.text}</button>)}</div>
    </div>
  );
}
