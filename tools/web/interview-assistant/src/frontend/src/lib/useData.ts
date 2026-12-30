import { useCallback, useEffect, useState } from "react";
import { get } from "./api";

export function useData<T>(path: string) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState("");
  const reload = useCallback(async () => {
    try { setData(await get<T>(path)); setError(""); } catch (e) { setError((e as Error).message); }
  }, [path]);
  useEffect(() => { void reload(); }, [reload]);
  return { data, error, reload, setData };
}
