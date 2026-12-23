export function ProxyBadge({
  label = "Proxy",
  title = "Entered by an admin on this player's behalf",
  className = "w-fit",
}: {
  label?: string;
  title?: string;
  className?: string;
} = {}) {
  return (
    <span
      className={`${className} rounded-sm border border-gilt-dark px-1 font-display text-[9px] uppercase tracking-widest text-parchment-dim`}
      title={title}
    >
      {label}
    </span>
  );
}
