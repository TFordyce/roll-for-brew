import { describe, expect, it } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import { RerollChainRows } from "./RerollChainRows";

describe("RerollChainRows", () => {
  it("labels a Swap Roll-off apart, shows its bare die, and leaves it out of the reroll count (issue #707)", () => {
    const html = renderToStaticMarkup(
      <RerollChainRows
        chain={[
          { layer: 1, roll: 1, modifier: 0, nat: null, badgeValue: 1, tied: false, swapRolloff: true },
          { layer: 2, roll: 9, modifier: 2, nat: null, badgeValue: 11, tied: false },
        ]}
      />,
    );
    expect(html).toContain("Swap roll-off");
    expect(html).not.toContain("Nat 1");
    expect(html).toContain("Reroll 1");
    expect(html).not.toContain("Reroll 2");
  });
});
