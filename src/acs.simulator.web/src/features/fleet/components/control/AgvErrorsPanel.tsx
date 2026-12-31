import React from 'react';
import { Button, Col, Flex, Form, Input, Popconfirm, Row, Select, Space, Typography } from 'antd';
import { BugOutlined, DeleteOutlined, WarningOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../../shared/ui/StatusBadge';
import { useFleetApi } from '../../hooks/useFleetApi';
import { useLanguage } from '../../../../contexts/LanguageContext';
import type { AgvPanelProps } from './types';

const { Text } = Typography;

const ERROR_TEMPLATES = [
  { name: 'SENSOR_FAILURE', label: 'Sensor Failure', color: '#faad14' },
  { name: 'MOTOR_OVERHEAT', label: 'Motor Overheat', color: '#fa8c16' },
  { name: 'OBSTACLE_DETECTED', label: 'Obstacle', color: '#fa541c' },
  { name: 'EMERGENCY_STOP', label: 'E-Stop', color: '#f5222d' },
  { name: 'LOCALIZATION_LOST', label: 'Localization Lost', color: '#cf1322' },
  { name: 'BATTERY_LOW', label: 'Battery Low', color: '#faad14' },
  { name: 'LOAD_DROPPED', label: 'Load Dropped', color: '#f5222d' },
  { name: 'COMMUNICATION_ERROR', label: 'Comm Error', color: '#fa8c16' },
];

/** Errors panel: inject templates/custom errors, list active errors, clear all. */
export const AgvErrorsPanel: React.FC<AgvPanelProps> = ({ agv, id, loading, run }) => {
  const { t } = useLanguage();
  const { addError, clearErrors, injectTemplate } = useFleetApi();
  const [errForm] = Form.useForm();
  const errors = agv.errors ?? [];

  return (
    <SectionCard
      title={t('panel.errorsTitle')}
      style={{ marginBottom: 16 }}
      extra={agv.errorCount > 0 ? <StatusBadge variant="error" text={t('panel.activeSuffix', { count: agv.errorCount })} /> : undefined}
    >
      <Flex vertical gap={12}>
        <Select
          placeholder={t('panel.injectPlaceholder')}
          style={{ width: '100%' }}
          loading={loading === 'tpl'}
          value={null as unknown as string}
          onChange={(v) => run('tpl', () => injectTemplate(id, v), t('control.errorInjected'))}
          options={ERROR_TEMPLATES.map((t) => ({
            value: t.name,
            label: (
              <Space size={6}>
                <WarningOutlined style={{ color: t.color }} />
                {t.label}
              </Space>
            ),
          }))}
        />

        <Form
          form={errForm}
          layout="vertical"
          size="small"
          onFinish={(v) => run('err', () => addError(id, v.errorType, v.errorDescription, v.errorLevel), t('control.errorInjected'))}
        >
          <Row gutter={8}>
            <Col span={16}>
              <Form.Item name="errorType" label={t('panel.errorType')} rules={[{ required: true, message: t('panel.errorTypeRequired') }]} style={{ marginBottom: 8 }}>
                <Input placeholder="e.g. EMERGENCY_STOP" />
              </Form.Item>
            </Col>
            <Col span={8}>
              <Form.Item name="errorLevel" label={t('panel.level')} initialValue="WARNING" style={{ marginBottom: 8 }}>
                <Select options={[
                  { label: 'WARNING', value: 'WARNING' },
                  { label: 'FATAL', value: 'FATAL' },
                ]} />
              </Form.Item>
            </Col>
          </Row>
          <Form.Item name="errorDescription" label={t('panel.description')} rules={[{ required: true, message: t('panel.descriptionRequired') }]} style={{ marginBottom: 8 }}>
            <Input placeholder={t('panel.descriptionPlaceholder')} />
          </Form.Item>
          <Space>
            <Button htmlType="submit" type="primary" icon={<BugOutlined />} loading={loading === 'err'}>
              {t('panel.injectError')}
            </Button>
            <Popconfirm
              title={t('panel.clearAllErrors')}
              description={t('panel.clearErrorsDesc')}
              okText="Clear all"
              okButtonProps={{ danger: true }}
              onConfirm={() => run('clr', () => clearErrors(id), t('control.errorsCleared'))}
            >
              <Button danger icon={<DeleteOutlined />} loading={loading === 'clr'} disabled={agv.errorCount === 0}>
                {t('panel.clearAll')}
              </Button>
            </Popconfirm>
          </Space>
        </Form>

        {errors.length > 0 ? (
          <Flex vertical gap={6}>
            {errors.map((e, i) => (
              <div key={`${e.errorType}-${i}`} className="inline-message-row">
                <StatusBadge variant={e.errorLevel === 'FATAL' ? 'error' : 'warning'} text={e.errorLevel} dot={false} />
                <div>
                  <Text strong style={{ fontSize: 12 }}>{e.errorType}</Text>
                  {e.description && <div><Text type="secondary" style={{ fontSize: 11 }}>{e.description}</Text></div>}
                </div>
              </div>
            ))}
          </Flex>
        ) : (
          <Text type="secondary" style={{ fontSize: 12 }}>{t('panel.noActiveErrors')}</Text>
        )}
      </Flex>
    </SectionCard>
  );
};
