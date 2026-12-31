import React from 'react';
import { Button, Flex, Form, Input, InputNumber, Typography } from 'antd';
import type { FormInstance } from 'antd';
import { ApiOutlined, CloudSyncOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../shared/ui/SectionCard';
import type { IPumpSnapshot, IWorkflowSummary } from '../../../types/pump';
import { WorkflowPicker } from './WorkflowPicker';
import { useLanguage } from '../../../contexts/LanguageContext';

const { Text } = Typography;

interface Props {
  state: IPumpSnapshot | null;
  cfgForm: FormInstance;
  busy: string | null;
  active: boolean;
  workflows: IWorkflowSummary[];
  selectedIds: number[];
  onSaveConfig: (values: { baseUrl?: string; apiKey?: string; intervalSeconds?: number; targetRunning?: number }) => Promise<boolean>;
  onLoadWorkflows: () => void;
  onSaveIds: (ids: number[]) => void;
}

/** Settings tab: ACS connection form + workflow picker. */
export const PumpSettingsPanel: React.FC<Props> = ({
  state, cfgForm, busy, active, workflows, selectedIds,
  onSaveConfig, onLoadWorkflows, onSaveIds,
}) => {
  const { t } = useLanguage();
  const handleSave = async () => {
    const values = await cfgForm.validateFields();
    const ok = await onSaveConfig(values);
    if (ok) cfgForm.setFieldValue('apiKey', '');
  };

  return (
    <Flex vertical gap={12} className="full-height-column">
      <SectionCard title={<><ApiOutlined /> {t('pump.acsConnection')}</>} uiVariant="compact">
        <Form
          form={cfgForm}
          layout="vertical"
          key={state?.baseUrl ?? 'x'}
          initialValues={{
            baseUrl: state?.baseUrl ?? '',
            intervalSeconds: state?.intervalSeconds ?? 15,
            targetRunning: state?.targetRunning ?? 5,
          }}
        >
          <Flex gap={12} wrap>
            <Form.Item name="baseUrl" label={t('pump.acsBaseUrl')} style={{ flex: 2, minWidth: 240, marginBottom: 12 }}>
              <Input placeholder={state?.baseUrl ?? 'http://127.0.0.1:9051'} />
            </Form.Item>
            <Form.Item name="apiKey" label={t('pump.apiKey')} style={{ flex: 2, minWidth: 240, marginBottom: 12 }}>
              <Input.Password placeholder={state?.hasApiKey ? t('pump.apiKeySaved') : t('pump.apiKeyEnter')} autoComplete="off" />
            </Form.Item>
            <Form.Item name="intervalSeconds" label={t('pump.interval')} style={{ width: 140, marginBottom: 12 }}>
              <InputNumber min={1} max={3600} style={{ width: '100%' }} />
            </Form.Item>
            <Form.Item name="targetRunning" label={t('pump.maxRunning')} style={{ width: 150, marginBottom: 12 }}>
              <InputNumber min={0} max={1000} style={{ width: '100%' }} />
            </Form.Item>
          </Flex>
        </Form>
        <Flex gap={8} wrap>
          <Button type="primary" onClick={() => void handleSave()} loading={busy === 'cfg'}>
            Save configuration
          </Button>
          <Button icon={<CloudSyncOutlined />} onClick={onLoadWorkflows} loading={busy === 'loadWf'}>
            Load workflows from ACS
          </Button>
        </Flex>
        <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: 10 }}>
          Empty Base URL uses the general simulator ACS API URL. Key priority: ACS_PUMP_API_KEY (or ACS_API_KEY) env,
          then Simulator:PumpApiKey config, then the key saved here.
        </Text>
      </SectionCard>

      <WorkflowPicker
        workflows={workflows}
        selectedIds={selectedIds}
        active={active}
        onSaveIds={onSaveIds}
        onLoad={onLoadWorkflows}
        loading={busy === 'loadWf'}
      />
    </Flex>
  );
};
