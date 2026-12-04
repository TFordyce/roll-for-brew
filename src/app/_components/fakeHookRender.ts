import type { ReactElement, ReactNode } from "react";

// Test-only: drives a useState-only client component without a DOM. Tests
// route React's useState here (vi.mock("react")), call the component as a
// function, and invoke its buttons' real onClick handlers between renders.
export function createFakeHooks() {
  let slots: unknown[] = [];
  let cursor = 0;

  function useState<T>(initial: T | (() => T)) {
    const index = cursor++;
    if (!(index in slots)) slots[index] = typeof initial === "function" ? (initial as () => T)() : initial;
    const set = (next: T | ((prev: T) => T)) => {
      slots[index] = typeof next === "function" ? (next as (prev: T) => T)(slots[index] as T) : next;
    };
    return [slots[index] as T, set] as const;
  }

  function render<P>(Component: (props: P) => ReactNode, props: P): ReactNode {
    cursor = 0;
    return Component(props);
  }

  function reset() {
    slots = [];
    cursor = 0;
  }

  return { useState, render, reset };
}

export function findButtons(node: ReactNode): ReactElement<Record<string, unknown>>[] {
  if (Array.isArray(node)) return node.flatMap(findButtons);
  if (!node || typeof node !== "object" || !("props" in node)) return [];
  const element = node as ReactElement<Record<string, unknown>>;
  const own = element.type === "button" ? [element] : [];
  return [...own, ...findButtons(element.props.children as ReactNode)];
}
