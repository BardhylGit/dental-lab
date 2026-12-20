import { useEffect, useState } from 'react';

/** The value after it stopped changing for `delay` ms (search pickers send one request per pause, not per key). */
export function useDebounced(value: string, delay = 300): string {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay);
    return () => clearTimeout(timer);
  }, [value, delay]);
  return debounced;
}
