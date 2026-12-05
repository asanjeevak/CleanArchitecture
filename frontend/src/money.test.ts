import { describe, expect, it } from "vitest";
import { calculateTotal } from "./money";

describe("calculateTotal", () => {
  it("uses integer cents for multi-line cart totals", () => {
    expect(calculateTotal([
      { unitPrice: 12.5, quantity: 2 },
      { unitPrice: 0.1, quantity: 3 },
    ])).toBe(25.3);
  });

  it("returns zero for an empty cart", () => {
    expect(calculateTotal([])).toBe(0);
  });
});