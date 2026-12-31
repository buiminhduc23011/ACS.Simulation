import { useEffect, useRef, useState } from 'react';

/** Đo chiều cao vùng table để chỉ body scroll, giữ pagination cố định đáy. */
export function useTableAreaY(active: boolean) {
  const ref = useRef<HTMLDivElement>(null);
  const [y, setY] = useState(400);
  useEffect(() => {
    const el = ref.current;
    if (!active || !el) return;
    const update = () => setY(Math.max(200, el.clientHeight - 104));
    update();
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => ro.disconnect();
  }, [active]);
  return { ref, y };
}
