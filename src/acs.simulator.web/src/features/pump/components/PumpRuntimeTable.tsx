import React from 'react';
import { Button, Popconfirm, Space, Table, Tooltip, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { StopOutlined } from '@ant-design/icons';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import type { IWorkflowRuntime } from '../../../types/pump';
import { useTableAreaY } from '../hooks/useTableAreaY';

const { Text } = Typography;

interface Props {
  runtimes: IWorkflowRuntime[];
  wfName: (id: number) => string;
  wfCount: number;
  busy: string | null;
  active: boolean;
  onCancelTx: (txId: number) => void;
}

function statePill(r: IWorkflowRuntime) {
  if (r.lastState === 'Running') return <StatusBadge variant="info" text="Running" />;
  if (r.lastState === 'Pending' || r.lastState === 'Created') return <StatusBadge variant="warning" text={r.lastState} />;
  if (r.lastState === 'Completed') return <StatusBadge variant="success" text="Completed" />;
  if (r.lastState === 'Failed' || r.lastState === 'Cancelled' || r.lastState === 'Canceled' || r.lastState === 'Timeout')
    return <StatusBadge variant="error" text={r.lastState} />;
  if (r.lastState) return <StatusBadge variant="neutral" text={r.lastState} dot={false} />;
  if (r.note) return <StatusBadge variant="error" text="error" />;
  return <Text type="secondary">—</Text>;
}

/** Bảng transaction runtime + nút cancel (có confirm). */
export const PumpRuntimeTable: React.FC<Props> = ({ runtimes, wfName, wfCount, busy, active, onCancelTx }) => {
  const area = useTableAreaY(active);

  const columns: ColumnsType<IWorkflowRuntime> = [
    {
      title: 'Workflow', key: 'wf', width: 220,
      render: (_, r) => (
        <Space direction="vertical" size={0}>
          <Text strong style={{ fontSize: 13 }}>#{r.workflowId} {wfName(r.workflowId)}</Text>
          <Text className="mono-muted">tx {r.lastTransactionId || '—'}</Text>
        </Space>
      ),
    },
    { title: 'State', key: 'state', width: 110, render: (_, r) => statePill(r) },
    {
      title: 'AGV', key: 'agv', width: 110,
      render: (_, r) => r.agvName
        ? <Text style={{ fontSize: 12 }}>{r.agvName}{r.commandAccepted ? ' ✓' : ''}</Text>
        : <Text type="secondary">—</Text>,
    },
    {
      title: 'Starts', dataIndex: 'startedCount', key: 'starts', width: 85, align: 'center',
      render: (v: number) => <Text strong>{v}</Text>, sorter: (a, b) => a.startedCount - b.startedCount,
    },
    {
      title: 'Note / Pending', key: 'note', ellipsis: true,
      render: (_, r) => (
        <Tooltip title={r.note || r.pendingReason || ''}>
          <Text type="secondary" style={{ fontSize: 12 }}>{r.note || r.pendingReason || '—'}</Text>
        </Tooltip>
      ),
    },
    {
      title: 'Checked', dataIndex: 'lastCheckedAt', key: 'checked', width: 100,
      render: (v?: string | null) => v
        ? <Text type="secondary" style={{ fontSize: 11 }}>{new Date(v).toLocaleTimeString()}</Text>
        : <Text type="secondary">—</Text>,
    },
    {
      title: '', key: 'actions', width: 56, align: 'right',
      render: (_, r) => {
        const busyTx = r.lastState === 'Pending' || r.lastState === 'Running' || r.lastState === 'Created';
        if (!busyTx || !r.lastTransactionId) return null;
        return (
          <Popconfirm
            title={`Cancel tx ${r.lastTransactionId}?`}
            description="ACS will cancel the running transaction for this workflow."
            okText="Cancel tx" okButtonProps={{ danger: true }}
            onConfirm={() => onCancelTx(r.lastTransactionId)}
          >
            <Button type="text" size="small" danger icon={<StopOutlined />} loading={busy === `cancel_${r.lastTransactionId}`} />
          </Popconfirm>
        );
      },
    },
  ];

  const pager = {
    pageSize: 15,
    showSizeChanger: true,
    pageSizeOptions: ['10', '15', '20', '50'],
    showTotal: (total: number) => `Total: ${total} workflows`,
  };

  return (
    <div ref={area.ref} style={{ flex: 1, minHeight: 0, overflow: 'hidden' }}>
      <Table<IWorkflowRuntime>
        dataSource={runtimes}
        columns={columns}
        rowKey="workflowId"
        size="small"
        scroll={{ x: 760, y: area.y }}
        pagination={pager}
        locale={{ emptyText: wfCount === 0 ? 'No workflows selected — open Settings tab to pick workflows' : 'No runtime data yet' }}
      />
    </div>
  );
};
