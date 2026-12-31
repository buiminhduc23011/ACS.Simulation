import React, { useCallback, useEffect, useState } from 'react';
import { Button, Col, Flex, Form, Input, InputNumber, Row, Switch, Typography, message } from 'antd';
import { ApiOutlined, CloudServerOutlined, SafetyCertificateOutlined, ReloadOutlined } from '@ant-design/icons';
import { useConfigStore } from '../../../store/configStore';
import { useLayoutStore } from '../../../store/layoutStore';
import { useLanguage } from '../../../contexts/LanguageContext';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { configApi } from '../api/configApi';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';

const { Text } = Typography;

export const SettingsPage: React.FC = () => {
  const { mqtt, acsApi, setConfig } = useConfigStore();
  const { t } = useLanguage();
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

  // Đồng nhất với các trang khác: title ở global header, không lặp heading trong content
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const setHeaderRight = useLayoutStore((s) => s.setHeaderRight);
  useEffect(() => {
    setHeaderLeft(
      <div className="page-title-stack" style={{ lineHeight: 1.2 }}>
        <div><Text strong style={{ fontSize: 14 }}>{t('settings.title')}</Text></div>
        <Text type="secondary" style={{ fontSize: 11 }}>{t('settings.subtitle')}</Text>
      </div>,
    );
    setHeaderRight(
      <Button icon={<ReloadOutlined />} loading={loadingConfig} onClick={() => void loadConfig()}>
        {t('common.reload')}
      </Button>,
    );
    return () => { setHeaderLeft(null); setHeaderRight(null); };
  }, [setHeaderLeft, setHeaderRight, loadingConfig, loadConfig, t]);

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
      {loadError && (
        <Flex align="center" gap={8} wrap style={{ marginBottom: 16 }}>
          <StatusBadge variant="error" text={t('settings.loadFailed')} dot={false} />
          <Text type="danger" style={{ fontSize: 12 }}>{loadError}</Text>
          <Button size="small" onClick={() => void loadConfig()}>{t('settings.retry')}</Button>
        </Flex>
      )}
      {actionError && (
        <Flex align="center" gap={8} wrap style={{ marginBottom: 16 }}>
          <StatusBadge variant="error" text={t('settings.saveFailed')} dot={false} />
          <Text type="danger" style={{ fontSize: 12 }}>{actionError}</Text>
          <Button size="small" type="text" onClick={() => setActionError(null)}>{t('settings.dismiss')}</Button>
        </Flex>
      )}
      <Row gutter={[16, 16]}>
        <Col xs={24} md={12}>
          <SectionCard title={<><CloudServerOutlined /> {t('settings.mqttBroker')}</>} style={{ height: '100%' }}>
            <Form form={mqttForm} layout="vertical" initialValues={mqtt} onFinish={saveMqtt}>
              <Form.Item
                name="host"
                label={t('settings.host')}
                tooltip={t('settings.hostTooltip')}
                rules={[{ required: true, message: t('settings.hostRequired') }]}
              >
                <Input placeholder="127.0.0.1" />
              </Form.Item>
              <Form.Item
                name="port"
                label={t('settings.port')}
                rules={[{ required: true, message: t('settings.portRequired') }]}
              >
                <InputNumber style={{ width: '100%' }} min={1} max={65535} />
              </Form.Item>
              <Flex align="center" gap={8} wrap>
                <Button type="primary" htmlType="submit" loading={loading === 'mqtt'}>{t('settings.saveMqtt')}</Button>
                <Text type="secondary" style={{ fontSize: 12 }}>{t('settings.savedTo')}</Text>
              </Flex>
            </Form>
            <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: 16 }}>
              {t('settings.mqttNote')}
            </Text>
          </SectionCard>
        </Col>

        <Col xs={24} md={12}>
          <SectionCard title={<><ApiOutlined /> {t('settings.acsApi')}</>} style={{ height: '100%' }}>
            <Form form={acsForm} layout="vertical" initialValues={acsApi} onFinish={saveAcsApi}>
              <Form.Item
                name="baseUrl"
                label={t('settings.baseUrl')}
                tooltip={t('settings.baseUrlTooltip')}
                rules={[{ required: true, message: t('settings.baseUrlRequired') }]}
              >
                <Input placeholder="http://localhost:9050" />
              </Form.Item>
              <Button type="primary" htmlType="submit" loading={loading === 'acs'}>{t('settings.saveAcsApi')}</Button>
            </Form>
            <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: 12 }}>
              {t('settings.acsNote')}
            </Text>
          </SectionCard>
        </Col>

        <Col xs={24} md={12}>
          <SectionCard title={<><SafetyCertificateOutlined /> {t('settings.behavior')}</>}>
            <Flex align="center" justify="space-between" gap={16}>
              <div>
                <Text strong>{t('settings.collisionBlocking')}</Text>
                <div>
                  <Text type="secondary" style={{ fontSize: 12 }}>
                    {t('settings.collisionNote')}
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
