import { useEffect, useRef, useState } from "react";

/**
 * Ring buffer of rate samples for the sparkline (48 samples ≈ the last
 * ~40 seconds at the 800ms poll cadence, matching the design).
 */
export function useRateHistory(
  dlRate: number | undefined,
  ulRate: number | undefined,
  capacity = 48
) {
  const [hist, setHist] = useState<{ dl: number[]; ul: number[] }>(() => ({
    dl: new Array(capacity).fill(0),
    ul: new Array(capacity).fill(0),
  }));
  const latest = useRef({ dl: 0, ul: 0 });
  latest.current = { dl: dlRate ?? 0, ul: ulRate ?? 0 };

  useEffect(() => {
    const timer = setInterval(() => {
      setHist((h) => ({
        dl: [...h.dl, latest.current.dl].slice(-capacity),
        ul: [...h.ul, latest.current.ul].slice(-capacity),
      }));
    }, 800);
    return () => clearInterval(timer);
  }, [capacity]);

  return hist;
}
