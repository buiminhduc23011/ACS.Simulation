import React, { useEffect, useState } from 'react';
import { Alert, Button, Col, Form, Input, InputNumber, Row, Switch, Typography, message } from 'antd';
import { SettingOutlined, ApiOutlined, CloudServerOutlined, SafetyCertificateOutlined } from '@ant-design/icons';
import { useConfigStore } from '../../../store/configStore';
import { PageHeader } from '../../../shared/ui/PageHeader';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { configApi } from '../api/configApi';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';

const { Text } = Typography;

export const SettingsPage: React.FC = () => {
  const { mqtt, acsApi, setConfig } = useConfigStore();
  const [mqttForm] = Form.useForm();
  const [acsForm] = Form.useForm();
  const [loading, setLoading] = useState<string | null>(null);
  const [collisionBlocking, setCollisionBlocking] = useState(false);

  useEffect(() => {
    configApi.get()
      .then((data) => {
        setConfig({ mqtt: data.mqtt, acsApi: data.acsApi });
        setCollisionBlocking(Boolean(data.collisionBlockingEnabled));
        mqttForm.setFieldsValue(data.mqtt);
        acsForm.setFieldsValue(data.acsApi);
      })
      .catch((err) => message.error(getApiErrorMessage(err, 'Cannot load simulator config')));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const saveMqtt = async () => {
    const values = await mqttForm.validateFields();
    setLoading('mqtt');
    try {
      await configApi.setMqtt(values.host, values.port);
      message.success('MQTT config saved (applies to new AGVs)');
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Cannot save MQTT config'));
    } finally { setLoading(null); }
  };

  const saveAcsApi = async () => {
    const values = await acsForm.validateFields();
    setLoading('acs');
    try {
      await configApi.setAcsApi(values.baseUrl);
      message.success('ACS API config saved');
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Cannot save ACS API config'));
    } finally { setLoading(null); }
  };

  const saveCollision = async (enabled: boolean) => {
    setLoading('collision');
    try {
      await configApi.setCollisionBlocking(enabled);
      setCollisionBlocking(enabled);
      message.success(enabled ? 'Collision blocking enabled' : 'Collision blocking disabled');
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Cannot update collision blocking'));
    } finally { setLoading(null); }
  };

  return (
    <div>
      <PageHeader
        icon={<SettingOutlined />}
        title="Settings"
        subtitle="Connection and simulator behavior"
      />
      <Row gutter={[16, 16]}>
        <Col xs={24} md={12}>
          <SectionCard title={<><CloudServerOutlined /> MQTT Broker</>} style={{ height: '100%' }}>
            <Form form={mqttForm} layout="vertical" initialValues={mqtt} onFinish={saveMqtt}>
              <Form.Item name="host" label="Host" rules={[{ required: true, message: 'Enter MQTT broker host' }]}>
                <Input placeholder="127.0.0.1" />
              </Form.Item>
              <Form.Item name="port" label="Port" rules={[{ required: true }]}>
                <InputNumber style={{ width: '100%' }} min={1} max={65535} />
              </Form.Item>
              <Button type="primary" htmlType="submit" loading={loading === 'mqtt'}>Save MQTT</Button>
            </Form>
            <Alert
              style={{ marginTop: 16 }}
              type="info"
              showIcon
              message="Applies to AGVs created after saving"
              description="Existing AGVs keep their current MQTT connection until restarted."
            />
          </SectionCard>
        </Col>

        <Col xs={24} md={12}>
          <SectionCard title={<><ApiOutlined /> ACS API</>} style={{ height: '100%' }}>
            <Form form={acsForm} layout="vertical" initialValues={acsApi} onFinish={saveAcsApi}>
              <Form.Item name="baseUrl" label="Base URL" rules={[{ required: true, message: 'Enter ACS API base URL' }]}>
                <Input placeholder="http://localhost:9050" />
              </Form.Item>
              <Button type="primary" htmlType="submit" loading={loading === 'acs'}>Save ACS API</Button>
            </Form>
            <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: 12 }}>
              Used to load maps from ACS and as the default base URL for Workflow Pump.
            </Text>
          </SectionCard>
        </Col>

        <Col xs={24} md={12}>
          <SectionCard title={<><SafetyCertificateOutlined /> Simulator Behavior</>}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 16 }}>
              <div>
                <Text strong>Collision blocking</Text>
                <div>
                  <Text type="secondary" style={{ fontSize: 12 }}>
                    When off, AGVs may pass through each other and ACS is solely responsible for routing.
                  </Text>
                </div>
              </div>
              <Switch
                checked={collisionBlocking}
                loading={loading === 'collision'}
                onChange={(checked) => void saveCollision(checked)}
              />
            </div>
          </SectionCard>
        </Col>
      </Row>
    </div>
  );
};
