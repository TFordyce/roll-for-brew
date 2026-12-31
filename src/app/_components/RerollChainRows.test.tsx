import { describe, expect, it } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import { RerollChainRows } from "./RerollChainRows";

describe("RerollChainRows", () => {
  it("labels card roll-offs apart, shows their bare dice, and leaves them out of the reroll count (issues #707, #709)", () => {
    const html = renderToStaticMarkup(
      <RerollChainRows
        chain={[
          { layer: 1, roll: 1, modifier: 0, nat: null, badgeValue: 1, tied: false, rolloff: "swap" },
          { layer: 2, roll: 5, modifier: 0, nat: null, badgeValue: 5, tied: false, rolloff: "teaMaker" },
          { layer: 3, roll: 9, modifier: 2, nat: null, badgeValue: 11, tied: false },
        ]}
      />,
    );
    expect(html).toContain("Swap roll-off");
    expect(html).toContain("Tea-maker roll-off");
    expect(html).not.toContain("Nat 1");
    expect(html).toContain("Reroll 1");
    expect(html).not.toContain("Reroll 2");
  });

  it("shows a reroll's bare die, but keeps the modifier an older round was decided with (ADR 0014)", () => {
    const level = { layer: 1, roll: 6, nat: null, tied: false };
    const html = (modifier: number) =>
      renderToStaticMarkup(<RerollChainRows chain={[{ ...level, modifier, badgeValue: 6 + modifier }]} />);
    expect(html(0)).not.toContain(" = ");
    expect(html(3)).toContain(" = ");
  });
});
