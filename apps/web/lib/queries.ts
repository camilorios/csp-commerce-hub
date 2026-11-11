"use client";

import { useMutation, useMutationState, useQuery, useQueryClient, type UseQueryResult } from "@tanstack/react-query";
import { ensureDraft } from "./api";
import { useSession } from "./session";
import type { Order } from "./types";
import { useErrorMessage } from "./i18n";
import type { Loaded } from "./useLoader";

/**
 * Shared server data through TanStack Query (Diagnóstico 4.2): the catalog, categories, the user's cart and
 * subscriptions are fetched once and reused by every page; mutations update or invalidate the cache instead of
 * broadcasting window events.
 */
export const queryKeys = {
  catalog: (organizationId: string) => ["catalog", organizationId] as const,
  categories: () => ["categories"] as const,
  draft: (organizationId: string) => ["draft", organizationId] as const,
  subscriptions: (organizationId: string) => ["subscriptions", organizationId] as const,
  subscriptionSync: (organizationId: string) => ["subscriptionSync", organizationId] as const,
  useCases: (organizationId: string) => ["useCases", organizationId] as const,
};

const addToCartKey = (organizationId: string | null) => ["addToCart", organizationId] as const;

/** Adapts a query to the { data, error, loading, reload } shape the pages use; errors in the active language. */
export function useLoaded<T>(q: UseQueryResult<T>, enabled = true): Loaded<T> {
  const describe = useErrorMessage();
  return {
    data: q.data ?? null,
    error: q.error ? describe(q.error) : null,
    loading: enabled && q.isPending,
    reload: () => void q.refetch(),
  };
}

export function useCatalog(): Loaded<Awaited<ReturnType<ReturnType<typeof useSession>["api"]["allCatalog"]>>> {
  const { api, organizationId } = useSession();
  const q = useQuery({
    queryKey: queryKeys.catalog(organizationId ?? ""),
    queryFn: () => api.allCatalog(organizationId!),
    enabled: !!organizationId,
    staleTime: 5 * 60_000,
  });
  return useLoaded(q, !!organizationId);
}

/** Use-case recommendations with the catalog items each license matches for this organization (Diagnóstico 4.4). */
export function useUseCases() {
  const { api, organizationId } = useSession();
  const q = useQuery({
    queryKey: queryKeys.useCases(organizationId ?? ""),
    queryFn: () => api.useCases(organizationId!),
    enabled: !!organizationId,
    staleTime: 5 * 60_000,
  });
  return useLoaded(q, !!organizationId);
}

export function useCategories() {
  const { api } = useSession();
  return useLoaded(useQuery({ queryKey: queryKeys.categories(), queryFn: () => api.categories(), staleTime: 5 * 60_000 }));
}

/** The signed-in user's own cart (their draft order), or null when they have none yet. */
export function useDraft() {
  const { api, organizationId } = useSession();
  const q = useQuery({
    queryKey: queryKeys.draft(organizationId ?? ""),
    queryFn: async () => (await api.orders(organizationId!, "Draft"))[0] ?? null,
    enabled: !!organizationId,
  });
  return useLoaded(q, !!organizationId);
}

/** "Mis suscripciones". SYNC-ONLINE-01: `refetchInterval` keeps it fresh while a change is pending (light polling). */
export function useSubscriptions(refetchInterval: number | false = false) {
  const { api, organizationId } = useSession();
  const q = useQuery({
    queryKey: queryKeys.subscriptions(organizationId ?? ""),
    queryFn: () => api.subscriptions(organizationId!),
    enabled: !!organizationId,
    refetchInterval,
  });
  return useLoaded(q, !!organizationId);
}

/** SYNC-ONLINE-01: when "Mis suscripciones" was last read from Microsoft, pending changes and the "Actualizar" button. */
export function useSubscriptionSyncStatus(refetchInterval: number | false = false) {
  const { api, organizationId } = useSession();
  const q = useQuery({
    queryKey: queryKeys.subscriptionSync(organizationId ?? ""),
    queryFn: () => api.subscriptionSyncStatus(organizationId!),
    enabled: !!organizationId,
    refetchInterval,
    // A status that cannot be read only hides the freshness line; it never blocks the page.
    retry: false,
  });
  return useLoaded(q, !!organizationId);
}

/** Reloads "Mis suscripciones" after a change requested from it (SUBS-QTY-01: the card shows the change's state). */
export function useSubscriptionsCache() {
  const queryClient = useQueryClient();
  const { organizationId } = useSession();
  return {
    invalidate: () => Promise.all([
      queryClient.invalidateQueries({ queryKey: queryKeys.subscriptions(organizationId ?? "") }),
      queryClient.invalidateQueries({ queryKey: queryKeys.subscriptionSync(organizationId ?? "") }),
    ]),
  };
}

/** Cart cache helpers for pages that change the cart through other endpoints. */
export function useCartCache() {
  const queryClient = useQueryClient();
  const { organizationId } = useSession();
  return {
    set: (order: Order) => queryClient.setQueryData(queryKeys.draft(order.organizationId), order.status === "Draft" ? order : null),
    invalidate: () => queryClient.invalidateQueries({ queryKey: queryKeys.draft(organizationId ?? "") }),
  };
}

/** Adds a catalog item to the user's cart; the header badge counts it optimistically while the request runs. */
export function useAddToCart() {
  const { api, organizationId } = useSession();
  const cart = useCartCache();
  return useMutation({
    mutationKey: addToCartKey(organizationId),
    mutationFn: async ({ itemId, quantity }: { itemId: string; quantity: number }) => {
      const draft = await ensureDraft(api, organizationId!);
      return api.addItem(draft, itemId, quantity);
    },
    onSuccess: (order) => cart.set(order),
    onSettled: () => cart.invalidate(),
  });
}

/** Number of lines in the user's cart, including additions still in flight. */
export function useCartCount(): number {
  const { organizationId } = useSession();
  const draft = useDraft();
  const pending = useMutationState({ filters: { mutationKey: addToCartKey(organizationId), status: "pending" } }).length;
  return (draft.data?.lines.length ?? 0) + pending;
}
