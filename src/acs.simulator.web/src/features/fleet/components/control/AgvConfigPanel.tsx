import React, { useEffect, useRef } from 'react';
import { Button, Col, Flex, Form, InputNumber, Row, Space, Typography } from 'antd';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { useFleetApi } from '../../hooks/useFleetApi';
import type { AgvPanelProps } from './types';

const { Text } = Typography;

/** Battery/Motion config panel: battery level, charge/drain durations, speed/accel limits. */
export const AgvConfigPanel: React.FC<AgvPanelProps> = ({ agv, id, loading, run }) => {
  const { setBattery, setBatteryConfig, setBatteryDrainConfig, setMotionConfig } = useFleetApi();
  const [batteryForm] = Form.useForm();
  const [batteryConfigForm] = Form.useForm();
  const [batteryDrainForm] = Form.useForm();
  const [motionForm] = Form.useForm();
  const batterySyncRef = useRef('');
  const motionSyncRef = useRef('');
  const chargeSyncRef = useRef('');
  const drainSyncRef = useRef('');

  useEffect(() => {
    const key = `${id}|${Math.round((agv.batteryLevel ?? 0) * 10)}`;
    if (batterySyncRef.current !== key) {
      batterySyncRef.current = key;
      batteryForm.setFieldsValue({ batteryLevel: agv.batteryLevel ?? 100 });
    }
  }, [id, agv.batteryLevel, batteryForm]);

  useEffect(() => {
    if (!agv.battery) return;
    const key = `${id}|${agv.battery.fullChargeHours}`;
    if (chargeSyncRef.current !== key) {
      chargeSyncRef.current = key;
      batteryConfigForm.setFieldsValue({ fullChargeHours: agv.battery.fullChargeHours });
    }
  }, [id, agv.battery, batteryConfigForm]);

  useEffect(() => {
    if (!agv.battery) return;
    const key = `${id}|${agv.battery.continuousOperatingHours}`;
    if (drainSyncRef.current !== key) {
      drainSyncRef.current = key;
      batteryDrainForm.setFieldsValue({ continuousOperatingHours: agv.battery.continuousOperatingHours });
    }
  }, [id, agv.battery, batteryDrainForm]);

  useEffect(() => {
    if (!agv.motion) return;
    const key = `${id}|${agv.motion.maxSpeed}|${agv.motion.acceleration}|${agv.motion.deceleration}`;
    if (motionSyncRef.current !== key) {
      motionSyncRef.current = key;
      motionForm.setFieldsValue(agv.motion);
    }
  }, [id, agv.motion, motionForm]);

  return (
    <SectionCard title="Battery / Motion Config" style={{ marginBottom: 16 }}>
      <Flex vertical gap={14}>
        <Form
          form={batteryForm}
          layout="inline"
          size="small"
          initialValues={{ batteryLevel: agv.batteryLevel ?? 100 }}
          onFinish={(v) => run('bat', () => setBattery(id, v.batteryLevel, false))}
        >
          <Form.Item name="batteryLevel" label="Battery (%)" rules={[{ required: true, message: 'Required' }]} style={{ marginBottom: 6 }}>
            <InputNumber min={0} max={100} precision={1} style={{ width: 110 }} />
          </Form.Item>
          <Button htmlType="submit" size="small" type="primary" loading={loading === 'bat'}>
            Set battery
          </Button>
        </Form>

        <Form
          form={batteryConfigForm}
          layout="inline"
          size="small"
          initialValues={{ fullChargeHours: agv.battery?.fullChargeHours ?? 0.8333 }}
          onFinish={(v) => run('battCfg', () => setBatteryConfig(id, v.fullChargeHours))}
        >
          <Form.Item
            name="fullChargeHours"
            label="Full charge (h)"
            tooltip="Linear time from 0 to 100%"
            rules={[{ required: true, message: 'Enter charge hours' }]}
            style={{ marginBottom: 6 }}
          >
            <InputNumber min={0.01} max={1000} step={0.1} precision={2} placeholder="e.g. 5.6" />
          </Form.Item>
          <Button htmlType="submit" size="small" type="primary" loading={loading === 'battCfg'}>
            Save charge time
          </Button>
        </Form>
        {agv.battery && (
          <Text type="secondary" style={{ fontSize: 11 }}>
            Charge rate ≈ {(agv.battery.chargeRatePerMinute ?? 0).toFixed(3)} %/min
          </Text>
        )}

        <Form
          form={batteryDrainForm}
          layout="inline"
          size="small"
          initialValues={{ continuousOperatingHours: agv.battery?.continuousOperatingHours ?? 8 }}
          onFinish={(v) => run('battDrain', () => setBatteryDrainConfig(id, v.continuousOperatingHours))}
        >
          <Form.Item
            name="continuousOperatingHours"
            label="Runtime (h)"
            tooltip="Linear time from 100% to 0% while driving"
            rules={[{ required: true, message: 'Enter runtime hours' }]}
            style={{ marginBottom: 6 }}
          >
            <InputNumber min={0.01} max={1000} step={0.5} precision={2} placeholder="e.g. 8" />
          </Form.Item>
          <Button htmlType="submit" size="small" type="primary" loading={loading === 'battDrain'}>
            Save runtime
          </Button>
        </Form>
        {agv.battery && (
          <Text type="secondary" style={{ fontSize: 11 }}>
            Drain rate ≈ {(agv.battery.drainRatePerMinute ?? 0).toFixed(3)} %/min while driving
          </Text>
        )}

        <Form
          form={motionForm}
          layout="vertical"
          size="small"
          initialValues={{
            maxSpeed: agv.motion?.maxSpeed ?? 1.5,
            acceleration: agv.motion?.acceleration ?? 0.8,
            deceleration: agv.motion?.deceleration ?? 0.8,
          }}
          onFinish={(v) => run('motion', () => setMotionConfig(id, v.maxSpeed, v.acceleration, v.deceleration))}
        >
          <Text type="secondary" style={{ fontSize: 11, display: 'block', marginBottom: 8 }}>
            Speed limit, acceleration and braking (edge speed is clamped by max speed).
          </Text>
          <Row gutter={8}>
            <Col span={8}>
              <Form.Item name="maxSpeed" label="Max speed (m/s)" rules={[{ required: true, message: 'Required' }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0.05} max={10} step={0.1} precision={2} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col span={8}>
              <Form.Item name="acceleration" label="Accel (m/s²)" rules={[{ required: true, message: 'Required' }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0.05} max={10} step={0.1} precision={2} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col span={8}>
              <Form.Item name="deceleration" label="Decel (m/s²)" rules={[{ required: true, message: 'Required' }]} style={{ marginBottom: 8 }}>
                <InputNumber min={0.05} max={10} step={0.1} precision={2} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
          </Row>
          <Space>
            <Button htmlType="submit" size="small" type="primary" loading={loading === 'motion'}>
              Save motion limits
            </Button>
          </Space>
        </Form>
      </Flex>
    </SectionCard>
  );
};
