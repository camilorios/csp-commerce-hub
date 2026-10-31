import { BarChart3, FileLock, HardHat, KeyRound, Laptop, MessagesSquare, Phone, Rocket, ShieldCheck, Sparkles, type LucideIcon } from "lucide-react";

/** Icons per use case instead of emojis (Diagnóstico 5.1-3). */
const icons: Record<string, LucideIcon> = {
  "device-management": Laptop,
  "zero-touch": Rocket,
  "threat-protection": ShieldCheck,
  "secure-identity": KeyRound,
  collaboration: MessagesSquare,
  compliance: FileLock,
  copilot: Sparkles,
  frontline: HardHat,
  "teams-phone": Phone,
  analytics: BarChart3,
};

export function UseCaseIcon({ id, size = 24 }: { id: string; size?: number }) {
  const Icon = icons[id] ?? Sparkles;
  return <Icon size={size} aria-hidden="true" />;
}
