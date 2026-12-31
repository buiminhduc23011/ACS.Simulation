import React, { useState } from 'react';
import { Modal, Form, InputNumber, Switch, Typography, Divider, Space, Button } from 'antd';

const { Text } = Typography;

export interface ApplyAllValues {
  applyMotion: boolean;
  maxSpeed: number;
  acceleration: number;
  deceleration: number;
  applyActions: boolean;
  liftDurationMs: number;
  lowerDurationMs: number;
  genericActionDurationMs: number;
  loadStateDelayMs: number;
  applyBattery: boolean;
  fullChargeHours: number;
  applyBatteryDrain: boolean;
  continuousOperatingHours: number;
}

interface Props {
  open: boolean;
  targetCount: number;
  hasSelection: boolean;
  onClose: () => void;
  onSubmit: (values: ApplyAllValues, scope: 'selected' | 'all') => Promise<void>;
}

/** Apply nhanh 1 bộ thông số cho nhiều AGV: chọn scope selected/all + tick từng nhóm. */
export const ApplyAllConfigModal: React.FC<Props> = ({ open, targetCount, hasSelection, onClose, onSubmit }) => {
  const [form] = Form.useForm<ApplyAllValues>();
  const [loading, setLoading] = useState(false);
  const [applyMotion, setApplyMotion] = useState(true);
  const [applyActions, setApplyActions] = useState(true);
  const [applyBattery, setApplyBattery] = useState(true);
  const [applyBatteryDrain, setApplyBatteryDrain] = useState(true);

  const handleOk = async (scope: 'selected' | 'all') => {
    const values = await form.validateFields();
    setLoading(true);
    try {
      await onSubmit({ ...values, applyMotion, applyActions, applyBattery, applyBatteryDrain }, scope);
      onClose();
    } finally {
      setLoading(false);
    }
  };

  return (
    <Modal
      title={`Apply config ${hasSelection ? 'to selection / whole fleet' : 'to whole fleet'}`}
      open={open}
      onCancel={onClose}
      width={560}
      footer={null}
      destroyOnHidden={false}
    >
      <Text type="secondary" style={{ fontSize: 12 }}>
        Only checked groups are applied. Linear battery model: charge rate = 100 / (hours * 60) %/min;
        driving drain rate = 100 / (runtime hours * 60) %/min.
        {hasSelection ? ` Selected: ${targetCount} AGV(s).` : ' No AGV selected — applies to the whole fleet.'}
      </Text>
      <Form
        form={form}
        layout="vertical"
        style={{ marginTop: 12 }}
        initialValues={{
          maxSpeed: 1.5, acceleration: 0.8, deceleration: 0.8,
          liftDurationMs: 2000, lowerDurationMs: 2000, genericActionDurationMs: 3500, loadStateDelayMs: 250,
          fullChargeHours: 5.6,
          continuousOperatingHours: 8,
        }}
      >
        <Space align="center" style={{ width: '100%', justifyContent: 'space-between' }}>
          <Text strong>Speed / acceleration</Text>
          <Switch size="small" checked={applyMotion} onChange={setApplyMotion} />
        </Space>
        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', columnGap: 12, opacity: applyMotion ? 1 : 0.4, pointerEvents: applyMotion ? 'auto' : 'none' }}>
          <Form.Item name="maxSpeed" label="Max speed (m/s)" rules={[{ required: applyMotion }]}>
            <InputNumber min={0.05} max={10} step={0.1} precision={2} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="acceleration" label="Accel (m/s²)" rules={[{ required: applyMotion }]}>
            <InputNumber min={0.05} max={10} step={0.1} precision={2} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="deceleration" label="Decel (m/s²)" rules={[{ required: applyMotion }]}>
            <InputNumber min={0.05} max={10} step={0.1} precision={2} style={{ width: '100%' }} />
          </Form.Item>
        </div>

        <Divider style={{ margin: '8px 0' }} />
        <Space align="center" style={{ width: '100%', justifyContent: 'space-between' }}>
          <Text strong>Load handling durations (PICK/DROP)</Text>
          <Switch size="small" checked={applyActions} onChange={setApplyActions} />
        </Space>
        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', columnGap: 12, opacity: applyActions ? 1 : 0.4, pointerEvents: applyActions ? 'auto' : 'none' }}>
          <Form.Item name="liftDurationMs" label="PICK / LIFT (ms)" rules={[{ required: applyActions }]}>
            <InputNumber min={0} max={600000} step={100} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="lowerDurationMs" label="DROP / LOWER (ms)" rules={[{ required: applyActions }]}>
            <InputNumber min={0} max={600000} step={100} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="genericActionDurationMs" label="Generic action (ms)" rules={[{ required: applyActions }]}>
            <InputNumber min={0} max={600000} step={100} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="loadStateDelayMs" label="Load update delay (ms)" rules={[{ required: applyActions }]}>
            <InputNumber min={0} max={60000} step={50} style={{ width: '100%' }} />
          </Form.Item>
        </div>

        <Divider style={{ margin: '8px 0' }} />
        <Space align="center" style={{ width: '100%', justifyContent: 'space-between' }}>
          <Text strong>Full charge time 0→100%</Text>
          <Switch size="small" checked={applyBattery} onChange={setApplyBattery} />
        </Space>
        <div style={{ opacity: applyBattery ? 1 : 0.4, pointerEvents: applyBattery ? 'auto' : 'none' }}>
          <Form.Item
            name="fullChargeHours"
            label="Full charge (hours, e.g. 5.6)"
            rules={[{ required: applyBattery }]}
            extra={<Text type="secondary" style={{ fontSize: 11 }}>e.g. 5.6h → linear charge ≈ 0.298%/min</Text>}
          >
            <InputNumber min={0.01} max={1000} step={0.1} precision={2} style={{ width: '100%' }} />
          </Form.Item>
        </div>

        <Divider style={{ margin: '8px 0' }} />
        <Space align="center" style={{ width: '100%', justifyContent: 'space-between' }}>
          <Text strong>Continuous runtime 100→0%</Text>
          <Switch size="small" checked={applyBatteryDrain} onChange={setApplyBatteryDrain} />
        </Space>
        <div style={{ opacity: applyBatteryDrain ? 1 : 0.4, pointerEvents: applyBatteryDrain ? 'auto' : 'none' }}>
          <Form.Item
            name="continuousOperatingHours"
            label="Continuous runtime (hours, e.g. 8)"
            rules={[{ required: applyBatteryDrain }]}
            extra={<Text type="secondary" style={{ fontSize: 11 }}>e.g. 8h → driving drain ≈ 0.208%/min</Text>}
          >
            <InputNumber min={0.01} max={1000} step={0.5} precision={2} style={{ width: '100%' }} />
          </Form.Item>
        </div>

        <Space style={{ width: '100%', justifyContent: 'flex-end', marginTop: 8 }}>
          <Button onClick={onClose}>Cancel</Button>
          {hasSelection && (
            <Button onClick={() => void handleOk('selected')} loading={loading}>
              {`Apply to selected (${targetCount})`}
            </Button>
          )}
          <Button
            type="primary"
            onClick={() => void handleOk('all')}
            loading={loading}
          >
            Apply to whole fleet
          </Button>
        </Space>
      </Form>
    </Modal>
  );
};
