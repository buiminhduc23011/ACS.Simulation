import React, { useCallback, useEffect, useState } from 'react';
import { Button, Col, Flex, Form, Input, InputNumber, Row, Switch, Typography, message } from 'antd';
import { SettingOutlined, ApiOutlined, CloudServerOutlined, SafetyCertificateOutlined, ReloadOutlined } from '@ant-design/icons';
import { useConfigStore } from '../../../store/configStore';
import { PageHeader } from '../../../shared/ui/PageHeader';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { configApi } from '../api/configApi';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';

const { Text } = Typography;

export const SettingsPage: React.FC = () => {
  const { mqtt, acsApi, setConfig } = useConfigStore();
  const [mqttForm] = Form.useForm();
  const [acsForm] = Form.useForm();
  const [loading, setLoading] = useState<string | null>(null);
  const [loadingConfig, setLoadingConfig] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [collisionBlocking, setCollisionBlocking] = useState(false);

  const loadConfig = useCallback(async () => {
    setLoadingConfig(true);
    setLoadError(null);
    try {
      const data = await configApi.get();
      setConfig({ mqtt: data.mqtt, acsApi: data.acsApi });
      setCollisionBlocking(Boolean(data.collisionBlockingEnabled));
      mqttForm.setFieldsValue(data.mqtt);
      acsForm.setFieldsValue(data.acsApi);
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot load simulator config');
      setLoadError(msg);
      message.error(msg);
    } finally {
      setLoadingConfig(false);
    }
  }, [mqttForm, acsForm, setConfig]);

  useEffect(() => { void loadConfig(); }, [loadConfig]);

  const saveMqtt = async () => {
    const values = await mqttForm.validateFields();
    setLoading('mqtt');
    setActionError(null);
    try {
      await configApi.setMqtt(values.host, values.port);
      message.success('MQTT config saved (applies to new AGVs)');
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot save MQTT config');
      setActionError(msg);
      message.error(msg);
    } finally { setLoading(null); }
  };

  const saveAcsApi = async () => {
    const values = await acsForm.validateFields();
    setLoading('acs');
    setActionError(null);
    try {
      await configApi.setAcsApi(values.baseUrl);
      message.success('ACS API config saved');
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot save ACS API config');
      setActionError(msg);
      message.error(msg);
    } finally { setLoading(null); }
  };

  const saveCollision = async (enabled: boolean) => {
    setLoading('collision');
    setActionError(null);
    try {
      await configApi.setCollisionBlocking(enabled);
      setCollisionBlocking(enabled);
      message.success(enabled ? 'Collision blocking enabled' : 'Collision blocking disabled');
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot update collision blocking');
      setActionError(msg);
      message.error(msg);
    } finally { setLoading(null); }
  };

  return (
    <div>
      <PageHeader
        icon={<SettingOutlined />}
        title="Settings"
        subtitle="Connection and simulator behavior"
        actions={
          <Button icon={<ReloadOutlined />} loading={loadingConfig} onClick={() => void loadConfig()}>
            Reload
          </Button>
        }
      />
      {loadError && (
        <Flex align="center" gap={8} wrap style={{ marginBottom: 16 }}>
          <StatusBadge variant="error" text="Load failed" dot={false} />
          <Text type="danger" style={{ fontSize: 12 }}>{loadError}</Text>
          <Button size="small" onClick={() => void loadConfig()}>Retry</Button>
        </Flex>
      )}
      {actionError && (
        <Flex align="center" gap={8} wrap style={{ marginBottom: 16 }}>
          <StatusBadge variant="error" text="Save failed" dot={false} />
          <Text type="danger" style={{ fontSize: 12 }}>{actionError}</Text>
          <Button size="small" type="text" onClick={() => setActionError(null)}>Dismiss</Button>
        </Flex>
      )}
      <Row gutter={[16, 16]}>
        <Col xs={24} md={12}>
          <SectionCard title={<><CloudServerOutlined /> MQTT Broker</>} style={{ height: '100%' }}>
            <Form form={mqttForm} layout="vertical" initialValues={mqtt} onFinish={saveMqtt}>
              <Form.Item
                name="host"
                label="Host"
                tooltip="Broker host used for new AGV MQTT connections"
                rules={[{ required: true, message: 'Enter MQTT broker host' }]}
              >
                <Input placeholder="127.0.0.1" />
              </Form.Item>
              <Form.Item
                name="port"
                label="Port"
                rules={[{ required: true, message: 'Enter MQTT port' }]}
              >
                <InputNumber style={{ width: '100%' }} min={1} max={65535} />
              </Form.Item>
              <Flex align="center" gap={8} wrap>
                <Button type="primary" htmlType="submit" loading={loading === 'mqtt'}>Save MQTT</Button>
                <Text type="secondary" style={{ fontSize: 12 }}>Saved to runtime-config.json</Text>
              </Flex>
            </Form>
            <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: 16 }}>
              Applies to AGVs created after saving. Existing AGVs keep their current MQTT connection
              until they are recreated or restarted.
            </Text>
          </SectionCard>
        </Col>

        <Col xs={24} md={12}>
          <SectionCard title={<><ApiOutlined /> ACS API</>} style={{ height: '100%' }}>
            <Form form={acsForm} layout="vertical" initialValues={acsApi} onFinish={saveAcsApi}>
              <Form.Item
                name="baseUrl"
                label="Base URL"
                tooltip="Used to load maps and as default URL for Workflow Pump"
                rules={[{ required: true, message: 'Enter ACS API base URL' }]}
              >
                <Input placeholder="http://localhost:9050" />
              </Form.Item>
              <Button type="primary" htmlType="submit" loading={loading === 'acs'}>Save ACS API</Button>
            </Form>
            <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: 12 }}>
              Used to load maps from ACS and as the default base URL for Workflow Pump.
              Takes effect for new map loads and pump requests after saving; no restart required.
            </Text>
          </SectionCard>
        </Col>

        <Col xs={24} md={12}>
          <SectionCard title={<><SafetyCertificateOutlined /> Simulator Behavior</>}>
            <Flex align="center" justify="space-between" gap={16}>
              <div>
                <Text strong>Collision blocking</Text>
                <div>
                  <Text type="secondary" style={{ fontSize: 12 }}>
                    When off, AGVs may pass through each other and ACS is solely responsible for routing.
                    Applies immediately to all running AGVs.
                  </Text>
                </div>
              </div>
              <Switch
                checked={collisionBlocking}
                loading={loading === 'collision'}
                onChange={(checked) => void saveCollision(checked)}
              />
            </Flex>
          </SectionCard>
        </Col>
      </Row>
    </div>
  );
};
