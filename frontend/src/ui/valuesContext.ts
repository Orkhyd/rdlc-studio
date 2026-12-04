import { createContext, useContext } from 'react';
import type { ReportModel } from '../host';
import type { Layout } from '../state/layout';
import type { Values } from '../state/values';

export interface Computed { model: ReportModel; layout: Layout; values: Values }

/** Layout and evaluated values, computed once per document version for every panel. */
export const ValuesContext = createContext<Computed | null>(null);
export const useTheValues = () => useContext(ValuesContext);
