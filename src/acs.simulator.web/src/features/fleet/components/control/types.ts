import type { ISimAgv } from '../../../../types/agv';

export interface AgvPanelProps {
  agv: ISimAgv;
  id: string;
  loading: string | null;
  run: (key: string, fn: () => Promise<void>, successMsg?: string) => Promise<void>;
}
