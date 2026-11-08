import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { render } from "../test/intl";

const refresh = vi.hoisted(() => vi.fn());
vi.mock("next/navigation", () => ({ useRouter: () => ({ refresh }) }));

import { LanguageSwitcher } from "./LanguageSwitcher";

describe("LanguageSwitcher (Diagnóstico UX-12)", () => {
  afterEach(() => {
    document.cookie = "NEXT_LOCALE=; path=/; max-age=0";
    refresh.mockClear();
  });

  it("is a labelled group of toggle buttons named in their own language", () => {
    render(<LanguageSwitcher />);
    const group = screen.getByRole("group", { name: "Idioma" });
    const es = screen.getByRole("button", { name: "ES Español" });
    const en = screen.getByRole("button", { name: "EN English" });
    expect(group).toContainElement(es);
    expect(es).toHaveAttribute("aria-pressed", "true");
    expect(en).toHaveAttribute("aria-pressed", "false");
    expect(en).toHaveAttribute("lang", "en");
  });

  it("saves the choice in the cookie and re-renders the server tree", async () => {
    render(<LanguageSwitcher />);
    await userEvent.click(screen.getByRole("button", { name: "EN English" }));
    expect(document.cookie).toContain("NEXT_LOCALE=en");
    expect(refresh).toHaveBeenCalledOnce();
  });

  it("does nothing when the active language is chosen again", async () => {
    render(<LanguageSwitcher />, { language: "en" });
    expect(screen.getByRole("group", { name: "Language" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "EN English" }));
    expect(refresh).not.toHaveBeenCalled();
  });
});
