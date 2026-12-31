import React, { useEffect, useRef } from 'react';
import { Button, Col, Flex, Form, InputNumber, Popconfirm, Row, Space, Typography } from 'antd';
import { DeleteOutlined, VerticalAlignBottomOutlined, VerticalAlignTopOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../../shared/ui/StatusBadge';
import { useFleetApi } from '../../hooks/useFleetApi';
import { useLanguage } from '../../../../contexts/LanguageContext';
import type { AgvPanelProps } from './types';

const { Text } = Typography;

/** Load/Actions panel: manual lift/lower/clear loads + action durations. */
export const AgvLoadPanel: React.FC<AgvPanelProps> = ({ agv, id, loading, run }) => {
  const { t } = useLanguage();
  const { liftAgv, lowerAgv, clearLoads, setActionsConfig } = useFleetApi();
  const [actionsForm] = Form.useForm();
  const actionsSyncRef = useRef('');

  useEffect(() => {
    if (!agv.actions) return;
    const key = `${id}|${agv.actions.liftDurationMs}|${agv.actions.lowerDurationMs}|${agv.actions.genericActionDurationMs}|${agv.actions.loadStateDelayMs}`;
    if (actionsSyncRef.current !== key) {
      actionsSyncRef.current = key;
      actionsForm.setFieldsValue(agv.actions);
    }
  }, [id, agv.actions, actionsForm]);

  return (
    <SectionCard
      title={t('panel.loadActions')}
      style={{ marginBottom: 16 }}
      extra={<StatusBadge variant={agv.loadCount > 0 ? 'info' : 'neutral'} text={t('panel.loadsBadge', { count: agv.loadCount ?? 0 })} dot={false} />}
    >
      <Flex vertical gap={12}>
        <Flex gap={8} wrap>
          <Button
            size="small"
            icon={<VerticalAlignTopOutlined />}
            loading={loading === 'lift'}
            onClick={() => run('lift', () => liftAgv(id))}
          >
            {t('fleet.lift')}
          </Button>
          <Button
            size="small"
            icon={<VerticalAlignBottomOutlined />}
            loading={loading === 'lower'}
            onClick={() => run('lower', () => lowerAgv(id))}
          >
            {t('fleet.lower')}
          </Button>
          <Popconfirm
            title={t('panel.clearAllLoads')}
            description={t('panel.clearLoadsDesc')}
            okText={t('common.clear')}
            okButtonProps={{ danger: true }}
            onConfirm={() => run('clearLoads', () => clearLoads(id))}
          >
            <Button size="small" danger icon={<DeleteOutlined />} loading={loading === 'clearLoads'}>
              {t('panel.clearShelf')}
            </Button>
          </Popconfirm>
        </Flex>

        <Form
          form={actionsForm}
          layout="vertical"
          size="small"
          initialValues={{
            liftDurationMs: agv.actions?.liftDurationMs ?? 2000,
            lowerDurationMs: agv.actions?.lowerDurationMs ?? 2000,
            genericActionDurationMs: agv.actions?.genericActionDurationMs ?? 3500,
            loadStateDelayMs: agv.actions?.loadStateDelayMs ?? 250,
          }}
          onFinish={(v) => run('actions', () => setActionsConfig(id, v.liftDurationMs, v.lowerDurationMs, v.genericActionDurationMs, v.loadStateDelayMs))}
        >
          <Text type="secondary" style={{ fontSize: 11, display: 'block', marginBottom: 8 }}>
            {t('panel.actionsNote')}
          </Text>
          <Row gutter={8}>
            <Col span={12}>
              <Form.Item name="liftDurationMs" label={t('panel.pickLiftMs')} rules={[{ required: true, message: t('common.required') }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0} max={600000} step={100} precision={0} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col span={12}>
              <Form.Item name="lowerDurationMs" label={t('panel.dropLowerMs')} rules={[{ required: true, message: t('common.required') }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0} max={600000} step={100} precision={0} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
          </Row>
          <Row gutter={8}>
            <Col span={12}>
              <Form.Item name="genericActionDurationMs" label={t('panel.genericActionMs')} rules={[{ required: true, message: t('common.required') }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0} max={600000} step={100} precision={0} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col span={12}>
              <Form.Item name="loadStateDelayMs" label={t('panel.loadDelayMs')} rules={[{ required: true, message: t('common.required') }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0} max={60000} step={50} precision={0} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
          </Row>
          <Space>
            <Button htmlType="submit" size="small" type="primary" loading={loading === 'actions'}>
              {t('panel.saveActionDurations')}
            </Button>
          </Space>
        </Form>
      </Flex>
    </SectionCard>
  );
};
