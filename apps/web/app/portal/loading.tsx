/** Route-level skeleton while a portal page loads (Diagnóstico 4.1). */
export default function Loading() {
  return (
    <div role="status" aria-label="Cargando">
      <div className="skeleton skeleton-title" />
      <div className="skeleton-grid">{[0, 1, 2, 3].map((i) => <div key={i} className="skeleton skeleton-card" />)}</div>
    </div>
  );
}
