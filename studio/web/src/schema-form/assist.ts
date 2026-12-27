/**
 * An optional helper beside long text fields (Studio's AI writing). The form stays free of Studio: it renders whatever the
 * provider gives for a field, with the field's text and a way to replace it. With no provider (the MCP app), nothing shows.
 */
import { createContext, type ReactNode } from "react";

export type AssistField = { label: string; value: string; apply: (text: string) => void; rich: boolean };
export type AssistRender = (field: AssistField) => ReactNode;

export const AssistContext = createContext<AssistRender | null>(null);
