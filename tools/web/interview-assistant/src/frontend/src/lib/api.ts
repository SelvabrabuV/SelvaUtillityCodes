export class ApiError extends Error {
  constructor(message: string, public status: number) {
    super(message);
  }
}

function message(detail: unknown): string {
  if (typeof detail === "string") return detail;
  if (Array.isArray(detail)) return detail.map((d) => `${(d.loc ?? []).slice(1).join(" ")}: ${d.msg}`).join(". ");
  return "The request failed.";
}

export async function api<T = unknown>(path: string, method = "GET", body?: unknown): Promise<T> {
  const form = body instanceof FormData;
  let res: Response;
  try {
    res = await fetch(`/api${path}`, { method, body: form ? body : body === undefined ? undefined : JSON.stringify(body), headers: form || body === undefined ? {} : { "Content-Type": "application/json" } });
  } catch {
    throw new ApiError("Interview Assistant is not running. Start it with start.bat.", 0);
  }
  const data = await res.json().catch(() => null);
  if (!res.ok) throw new ApiError(message(data?.detail), res.status);
  return data as T;
}

export const get = <T,>(p: string) => api<T>(p);
export const post = <T = unknown,>(p: string, body?: unknown) => api<T>(p, "POST", body);
export const put = <T = unknown,>(p: string, body: unknown) => api<T>(p, "PUT", body);
export const patch = <T = unknown,>(p: string, body: unknown) => api<T>(p, "PATCH", body);
export const del = <T = unknown,>(p: string) => api<T>(p, "DELETE");

/** Fetches a file so that errors show in the app instead of a new tab. Returns warnings. */
export async function download(path: string): Promise<string> {
  const res = await fetch(`/api${path}`);
  if (!res.ok) throw new ApiError(message((await res.json().catch(() => null))?.detail), res.status);
  const cd = res.headers.get("content-disposition") ?? "";
  const name = /filename\*=utf-8''([^;]+)/i.exec(cd)?.[1] ?? /filename="?([^";]+)/i.exec(cd)?.[1] ?? "export";
  const a = document.createElement("a");
  a.href = URL.createObjectURL(await res.blob());
  a.download = decodeURIComponent(name);
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
  return res.headers.get("x-interview-assistant-warnings") ?? "";
}
