import React, { useMemo, useState } from 'react';
import { Button, Input, Space, Table, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { SearchOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { useTableAreaY } from '../hooks/useTableAreaY';
import { useLanguage } from '../../../contexts/LanguageContext';
import type { IWorkflowSummary } from '../../../types/pump';

const { Text } = Typography;

interface Props {
  workflows: IWorkflowSummary[];
  selectedIds: number[];
  active: boolean;
  onSaveIds: (ids: number[]) => void;
  onLoad: () => void;
  loading: boolean;
}

/** Workflow selection table with search + select all/none. */
export const WorkflowPicker: React.FC<Props> = ({ workflows, selectedIds, active, onSaveIds, onLoad, loading }) => {
  const { t } = useLanguage();
  const [search, setSearch] = useState('');
  const area = useTableAreaY(active);

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return q ? workflows.filter((w) => String(w.id).includes(q) || w.name.toLowerCase().includes(q)) : workflows;
  }, [workflows, search]);

  const columns: ColumnsType<IWorkflowSummary> = [
    {
      title: 'ID', dataIndex: 'id', width: 90, sorter: (a, b) => a.id - b.id,
      render: (v: number) => <Text strong style={{ fontFamily: 'var(--font-mono, monospace)' }}>#{v}</Text>,
    },
    { title: 'Name', dataIndex: 'name', ellipsis: true },
  ];

  return (
    <SectionCard
      title={t('pump.workflowsToPump')}
      noPadding
      style={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' }}
      styles={{ body: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' } }}
      extra={
        <Space size={8} wrap>
          <Input
            allowClear
            size="small"
            prefix={<SearchOutlined />}
            placeholder={t('pump.workflowFilter')}
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            style={{ width: 180 }}
          />
          <Button size="small" onClick={onLoad} loading={loading}>{t('pump.reloadFromAcs')}</Button>
          <Button size="small" onClick={() => onSaveIds(workflows.map((w) => w.id))}>{t('pump.selectAll')}</Button>
          <Button size="small" onClick={() => onSaveIds([])}>{t('pump.clearAll')}</Button>
        </Space>
      }
    >
      <div ref={area.ref} style={{ flex: 1, minHeight: 0, overflow: 'hidden' }}>
        <Table<IWorkflowSummary>
          dataSource={filtered}
          columns={columns}
          rowKey="id"
          size="small"
          scroll={{ x: 520, y: area.y }}
          rowSelection={{
            selectedRowKeys: selectedIds,
            onChange: (keys) => onSaveIds(keys.map(Number)),
            preserveSelectedRowKeys: true,
          }}
          pagination={{
            pageSize: 15,
            showSizeChanger: true,
            pageSizeOptions: ['10', '15', '20', '50'],
            showTotal: (total) => `Total: ${total} workflows`,
          }}
          locale={{ emptyText: workflows.length === 0 ? 'Loading workflows from ACS…' : 'No workflow matches filter' }}
        />
      </div>
    </SectionCard>
  );
};
