import {
  BadgeCheck, BarChart3, BookOpen, Boxes, CalendarClock, CreditCard, FileText, History, Home, LayoutDashboard, LifeBuoy, Lightbulb, MessagesSquare,
  Package, Receipt, ShoppingCart, RefreshCw, ShoppingBag, Store, Users, type LucideIcon,
} from "lucide-react";
import type { NavKey } from "../../lib/navigation";

/** CSPHUB-UI-05/06: one lucide icon per destination of the v2 shells. */
export const navIcons: Partial<Record<NavKey, LucideIcon>> = {
  summary: LayoutDashboard,
  organizations: Users,
  approvals: BadgeCheck,
  renewals: CalendarClock,
  changes: History,
  catalog: Boxes,
  useCases: Lightbulb,
  quotes: FileText,
  newSale: ShoppingCart,
  billing: CreditCard,
  sync: RefreshCw,
  support: LifeBuoy,
  supportDashboard: MessagesSquare,
  home: Home,
  marketplace: Store,
  solutions: Lightbulb,
  subscriptions: Package,
  statements: Receipt,
  myCases: LifeBuoy,
  learning: BookOpen,
  orders: ShoppingBag,
  plan: FileText,
  licenseUsage: BarChart3,
  licenseInsight: BarChart3,
};
