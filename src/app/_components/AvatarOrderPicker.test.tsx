import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import { createFakeHooks, findButtons } from "@/app/_components/fakeHookRender";

const hooks = vi.hoisted(() => ({ useState: null as null | ((initial: unknown) => unknown) }));
vi.mock("react", async (importOriginal) => {
  const actual = await importOriginal<typeof import("react")>();
  return {
    ...actual,
    useState: (initial: unknown) => (hooks.useState ? hooks.useState(initial) : actual.useState(initial)),
  };
});
vi.mock("@/lib/supabase/client", () => ({ createClient: () => ({}) }));
vi.mock("@/lib/supabase/orders", () => ({ submitOrder: vi.fn() }));
vi.mock("@/app/rounds/actions", () => ({ notifyOrderChangedAction: vi.fn() }));

const { AvatarOrderPicker } = await import("./AvatarOrderPicker");
const { submitOrder } = await import("@/lib/supabase/orders");
const submit = vi.mocked(submitOrder);

type Props = Parameters<typeof AvatarOrderPicker>[0];
const fake = createFakeHooks();

function mount(props: Omit<Props, "roundId" | "children">) {
  fake.reset();
  hooks.useState = fake.useState as (initial: unknown) => unknown;
  const full: Props = { roundId: "r1", children: <span>avatar</span>, ...props };
  const button = (label: string) => {
    const found = findButtons(fake.render(AvatarOrderPicker, full)).find((b) => b.props["aria-label"] === label);
    if (!found) throw new Error(`no ${label} button`);
    return found;
  };
  return {
    button,
    tap: async (label: string) => {
      await (button(label).props.onClick as () => Promise<void> | void)();
    },
  };
}

describe("AvatarOrderPicker (issue #660)", () => {
  beforeEach(() => {
    submit.mockReset();
    submit.mockResolvedValue(undefined);
    hooks.useState = null;
  });

  it("submits the suggested default when tapped, once", async () => {
    const picker = mount({ initialDrinkType: "tea", orderPlaced: false });

    await picker.tap("Order tea");
    await picker.tap("Order tea");

    expect(submit).toHaveBeenCalledTimes(1);
    expect(submit).toHaveBeenCalledWith({}, "r1", "tea");
    expect(picker.button("Order tea").props["aria-pressed"]).toBe(true);
  });

  it("does nothing when the saved Order for this round is tapped", async () => {
    const picker = mount({ initialDrinkType: "tea", orderPlaced: true });

    await picker.tap("Order tea");

    expect(submit).not.toHaveBeenCalled();
  });

  it("still submits a switch to the other drink", async () => {
    const picker = mount({ initialDrinkType: "tea", orderPlaced: true });

    await picker.tap("Order coffee");

    expect(submit).toHaveBeenCalledTimes(1);
    expect(submit).toHaveBeenCalledWith({}, "r1", "coffee");
  });

  it("goes back to a suggestion when the submit fails, so a retap retries", async () => {
    submit.mockRejectedValueOnce(new Error("boom"));
    const picker = mount({ initialDrinkType: "tea", orderPlaced: false });

    await picker.tap("Order tea");
    expect(picker.button("Order tea").props["aria-pressed"]).toBe(false);
    await picker.tap("Order tea");

    expect(submit).toHaveBeenCalledTimes(2);
  });

  it("draws a suggestion dashed and unpressed, and a placed Order filled and pressed", () => {
    const suggested = renderToStaticMarkup(
      <AvatarOrderPicker roundId="r1" initialDrinkType="tea" orderPlaced={false}>
        <span>avatar</span>
      </AvatarOrderPicker>,
    );
    expect(suggested).toContain('aria-pressed="false"');
    expect(suggested).not.toContain('aria-pressed="true"');
    expect(suggested).toContain("border-dashed");
    expect(suggested).toContain('title="Tea: tap to order"');
    expect(suggested).not.toContain("bg-ember text-parchment");

    const placed = renderToStaticMarkup(
      <AvatarOrderPicker roundId="r1" initialDrinkType="tea" orderPlaced>
        <span>avatar</span>
      </AvatarOrderPicker>,
    );
    expect(placed).toContain('aria-pressed="true"');
    expect(placed).toContain("bg-ember text-parchment");
    expect(placed).not.toContain("border-dashed");
  });
});
