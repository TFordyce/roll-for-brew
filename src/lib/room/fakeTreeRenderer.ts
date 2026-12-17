import React, { type Context, type ReactElement, type ReactNode } from "react";
import { renderToStaticMarkup } from "react-dom/server";

type EffectSlot = {
  deps?: readonly unknown[];
  cleanup?: (() => void) | void;
};

type ExternalStoreSlot = {
  subscribe: (onStoreChange: () => void) => () => void;
  unsubscribe: () => void;
};

type ComponentInstance = {
  component: unknown;
  hooks: unknown[];
  effects: Map<number, EffectSlot>;
  externalStores: Map<number, ExternalStoreSlot>;
};

type PendingEffect = {
  instance: ComponentInstance;
  slotIndex: number;
  deps?: readonly unknown[];
  create: () => (() => void) | void;
};

function depsEqual(prev?: readonly unknown[], next?: readonly unknown[]): boolean {
  if (!prev || !next || prev.length !== next.length) return false;
  for (let i = 0; i < prev.length; i += 1) {
    if (!Object.is(prev[i], next[i])) return false;
  }
  return true;
}

function getContextFromProviderType(type: unknown): Context<unknown> | null {
  if (!type || typeof type !== "object") return null;
  if ("_context" in type) return (type as { _context: Context<unknown> })._context;
  if ("_currentValue" in type) return type as unknown as Context<unknown>;
  return null;
}

function getContextDefault<T>(ctx: Context<T>): T {
  return (ctx as unknown as { _currentValue: T })._currentValue;
}

/**
 * Test-only React tree runner for Vitest's node environment.
 * Routes React hooks here via `vi.mock("react")` so client trees with
 * Context, useState, useEffect, useRef, useCallback, and useSyncExternalStore
 * can mount, update, run effects, and clean up without a DOM.
 */
export function createFakeTreeRenderer() {
  const instances = new Map<string, ComponentInstance>();
  let currentInstance: ComponentInstance | null = null;
  let hookCursor = 0;
  let contextValues = new Map<Context<unknown>, unknown>();
  let pendingEffects: PendingEffect[] = [];
  let rootElement: ReactNode = null;
  let resolvedTree: ReactNode = null;
  let mounted = false;
  let isRendering = false;
  let needsRerender = false;

  function scheduleRerender() {
    if (!mounted) return;
    if (isRendering) {
      needsRerender = true;
      return;
    }
    renderRoot();
  }

  function cleanupInstance(instance: ComponentInstance) {
    for (const effect of instance.effects.values()) {
      effect.cleanup?.();
    }
    instance.effects.clear();
    for (const sub of instance.externalStores.values()) {
      sub.unsubscribe();
    }
    instance.externalStores.clear();
  }

  function resolveNode(node: ReactNode, path: string, visited: Set<string>): ReactNode {
    if (node === null || node === undefined || typeof node === "boolean") return null;
    if (typeof node === "string" || typeof node === "number") return node;
    if (Array.isArray(node)) {
      return node.map((child, idx) => {
        const keyPart =
          child && typeof child === "object" && "key" in child && child.key != null
            ? `k:${String(child.key)}`
            : String(idx);
        return resolveNode(child, `${path}/${keyPart}`, visited);
      });
    }
    if (typeof node !== "object" || !("type" in node)) return node;

    const element = node as ReactElement<Record<string, unknown>>;
    const { type, props, key } = element;
    const nodePath = key != null ? `${path}[k:${String(key)}]` : path;

    if (type === React.Fragment) {
      const resolved = resolveNode(props.children as ReactNode, `${nodePath}/frag`, visited);
      return Array.isArray(resolved)
        ? React.createElement(React.Fragment, null, ...resolved)
        : React.createElement(React.Fragment, null, resolved);
    }

    const ctx = getContextFromProviderType(type);
    if (ctx) {
      const prevHas = contextValues.has(ctx);
      const prevVal = contextValues.get(ctx);
      contextValues.set(ctx, props.value);
      try {
        return resolveNode(props.children as ReactNode, `${nodePath}/ctx`, visited);
      } finally {
        if (prevHas) contextValues.set(ctx, prevVal);
        else contextValues.delete(ctx);
      }
    }

    if (typeof type === "function") {
      const fn = type as (p: Record<string, unknown>) => ReactNode;
      const instancePath = `${nodePath}/${fn.name || "Anon"}`;
      visited.add(instancePath);

      let instance = instances.get(instancePath);
      if (!instance || instance.component !== fn) {
        if (instance) cleanupInstance(instance);
        instance = {
          component: fn,
          hooks: [],
          effects: new Map(),
          externalStores: new Map(),
        };
        instances.set(instancePath, instance);
      }

      const prevInstance = currentInstance;
      const prevCursor = hookCursor;
      currentInstance = instance;
      hookCursor = 0;
      let rendered: ReactNode;
      try {
        rendered = fn(props);
      } finally {
        currentInstance = prevInstance;
        hookCursor = prevCursor;
      }

      return resolveNode(rendered, `${instancePath}/out`, visited);
    }

    if (typeof type === "string") {
      if (props.children === undefined) return element;
      const resolvedChildren = resolveNode(props.children as ReactNode, `${nodePath}/${type}`, visited);
      if (Array.isArray(resolvedChildren)) {
        const flat = resolvedChildren.map((c) =>
          Array.isArray(c) ? React.createElement(React.Fragment, null, ...c) : c,
        );
        return React.cloneElement(element, undefined, ...flat);
      }
      return React.cloneElement(element, undefined, resolvedChildren);
    }

    return element;
  }

  function renderRoot() {
    let passes = 0;
    do {
      if (++passes > 25) throw new Error("fakeTreeRenderer exceeded max render passes");
      needsRerender = false;
      isRendering = true;
      pendingEffects = [];
      const visited = new Set<string>();
      try {
        resolvedTree = resolveNode(rootElement, "root", visited);
      } finally {
        isRendering = false;
      }

      for (const [path, instance] of [...instances.entries()]) {
        if (!visited.has(path)) {
          cleanupInstance(instance);
          instances.delete(path);
        }
      }

      const effectsToRun = pendingEffects;
      pendingEffects = [];
      for (const effect of effectsToRun) {
        const prev = effect.instance.effects.get(effect.slotIndex);
        prev?.cleanup?.();
        const cleanup = effect.create();
        effect.instance.effects.set(effect.slotIndex, { deps: effect.deps, cleanup });
      }
    } while (needsRerender && mounted);
  }

  function requireInstance(hookName: string): ComponentInstance {
    if (!currentInstance) {
      throw new Error(`${hookName} called outside fakeTreeRenderer render`);
    }
    return currentInstance;
  }

  const hooks = {
    useState<T>(initial: T | (() => T)) {
      const instance = requireInstance("useState");
      const index = hookCursor++;
      if (!(index in instance.hooks)) {
        instance.hooks[index] = typeof initial === "function" ? (initial as () => T)() : initial;
      }
      const setState = (next: T | ((prev: T) => T)) => {
        const prev = instance.hooks[index] as T;
        const resolved = typeof next === "function" ? (next as (p: T) => T)(prev) : next;
        if (Object.is(prev, resolved)) return;
        instance.hooks[index] = resolved;
        scheduleRerender();
      };
      return [instance.hooks[index] as T, setState] as const;
    },

    useRef<T>(initial: T) {
      const instance = requireInstance("useRef");
      const index = hookCursor++;
      if (!(index in instance.hooks)) {
        instance.hooks[index] = { current: initial };
      }
      return instance.hooks[index] as { current: T };
    },

    useCallback<T extends (...args: never[]) => unknown>(fn: T, deps: readonly unknown[]): T {
      const instance = requireInstance("useCallback");
      const index = hookCursor++;
      const prev = instance.hooks[index] as { fn: T; deps: readonly unknown[] } | undefined;
      if (!prev || !depsEqual(prev.deps, deps)) {
        instance.hooks[index] = { fn, deps };
      }
      return (instance.hooks[index] as { fn: T }).fn;
    },

    useMemo<T>(factory: () => T, deps: readonly unknown[]): T {
      const instance = requireInstance("useMemo");
      const index = hookCursor++;
      const prev = instance.hooks[index] as { value: T; deps: readonly unknown[] } | undefined;
      if (!prev || !depsEqual(prev.deps, deps)) {
        instance.hooks[index] = { value: factory(), deps };
      }
      return (instance.hooks[index] as { value: T }).value;
    },

    useContext<T>(ctx: Context<T>): T {
      requireInstance("useContext");
      const key = ctx as Context<unknown>;
      return contextValues.has(key) ? (contextValues.get(key) as T) : getContextDefault(ctx);
    },

    useEffect(create: () => (() => void) | void, deps?: readonly unknown[]) {
      const instance = requireInstance("useEffect");
      const index = hookCursor++;
      const prev = instance.effects.get(index);
      if (!prev || deps === undefined || !depsEqual(prev.deps, deps)) {
        pendingEffects.push({ instance, slotIndex: index, deps, create });
      }
    },

    useSyncExternalStore<T>(
      subscribe: (onStoreChange: () => void) => () => void,
      getSnapshot: () => T,
    ): T {
      const instance = requireInstance("useSyncExternalStore");
      const index = hookCursor++;
      const existing = instance.externalStores.get(index);
      if (!existing || existing.subscribe !== subscribe) {
        existing?.unsubscribe();
        const unsubscribe = subscribe(() => scheduleRerender());
        instance.externalStores.set(index, { subscribe, unsubscribe });
      }
      return getSnapshot();
    },

    useActionState<S, P>(action: (state: S, payload: P) => S | Promise<S>, initialState: S) {
      const [state] = hooks.useState(initialState);
      return [state, action, false] as const;
    },
  };

  function mount(element: ReactNode) {
    unmount();
    mounted = true;
    rootElement = element;
    renderRoot();
    return {
      rerender(next: ReactNode) {
        rootElement = next;
        renderRoot();
      },
      unmount,
      html: () => renderToStaticMarkup(resolvedTree),
      tree: () => resolvedTree,
    };
  }

  function unmount() {
    mounted = false;
    for (const instance of instances.values()) {
      cleanupInstance(instance);
    }
    instances.clear();
    contextValues = new Map();
    rootElement = null;
    resolvedTree = null;
  }

  return { hooks, mount, unmount };
}

export function findElements(
  node: ReactNode,
  predicate: (el: ReactElement<Record<string, unknown>>) => boolean,
): ReactElement<Record<string, unknown>>[] {
  if (Array.isArray(node)) return node.flatMap((child) => findElements(child, predicate));
  if (!node || typeof node !== "object" || !("props" in node)) return [];
  const element = node as ReactElement<Record<string, unknown>>;
  const own = predicate(element) ? [element] : [];
  return [...own, ...findElements(element.props.children as ReactNode, predicate)];
}
