import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Badge, Button, Descriptions, Empty, Flex, Input, Modal, Space, Switch, Tabs, Tag, Tooltip, Typography, message,
} from 'antd';
import { ApiOutlined, CopyOutlined, PauseCircleOutlined, PlayCircleOutlined, ReloadOutlined } from '@ant-design/icons';
import type { IConformanceFinding, IInboundMqttMessage } from '../../../types/agv';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { useLanguage } from '../../../contexts/LanguageContext';
import { StatusBadge } from '../../../shared/ui/StatusBadge';

const { Text, Paragraph } = Typography;
const INBOUND_POLL_MS = 1500;

const DEBUG_SAFETY_ACTION_LABELS: Record<string, string> = {
  'acs.disablesafetyfront': 'Front LiDAR action (debug only)',
  'acs.disablesafetyrear': 'Rear LiDAR action (debug only)',
};

function formatJsonPayload(payload: string): string {
  try {
    return JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return payload;
  }
}

function formatTime(ts: string): string {
  try {
    return new Date(ts).toLocaleTimeString();
  } catch {
    return ts;
  }
}

function severityColor(severity: string): string {
  const upper = severity.toUpperCase();
  if (upper === 'ERROR' || upper === 'FATAL' || upper === 'CRITICAL') return 'red';
  if (upper === 'WARNING') return 'gold';
  return 'blue';
}

const ConformanceFindingsList: React.FC<{ findings: IConformanceFinding[] }> = ({ findings }) => (
  <Space direction="vertical" size={4} style={{ width: '100%' }}>
    {findings.map((f, index) => (
      <div key={`${f.ruleId}-${index}`} style={{ fontSize: 12 }}>
        <Space wrap size={4}>
          <Tag color={severityColor(f.severity)} style={{ marginInlineEnd: 0 }}>{f.severity}</Tag>
          <Text code style={{ fontSize: 11 }}>{f.ruleId}</Text>
          <Text>{f.message}</Text>
        </Space>
        {(f.expected || f.actual) && (
          <div style={{ color: 'var(--text-secondary)', marginTop: 2 }}>
            {f.expected && <span>expected: <Text code style={{ fontSize: 11 }}>{f.expected}</Text></span>}
            {f.expected && f.actual && <span> · </span>}
            {f.actual && <span>actual: <Text code style={{ fontSize: 11 }}>{f.actual}</Text></span>}
          </div>
        )}
      </div>
    ))}
  </Space>
);

function extractDebugSafetyActions(payload: string): { nodeId: string; label: string }[] {
  try {
    const order = JSON.parse(payload) as { nodes?: Array<{ nodeId?: string; actions?: Array<{ actionType?: string }> }> };
    return order.nodes?.flatMap((node) =>
      node.actions?.flatMap((action) => {
        const label = action.actionType ? DEBUG_SAFETY_ACTION_LABELS[action.actionType.toLowerCase()] : undefined;
        return label ? [{ nodeId: node.nodeId ?? '(unknown node)', label }] : [];
      }) ?? [],
    ) ?? [];
  } catch {
    return [];
  }
}

interface Props {
  id: string;
  manufacturer?: string;
  serialNumber: string;
  fetchInboundMessages: (id: string) => Promise<IInboundMqttMessage[]>;
  fetchOutboundState: (id: string) => Promise<Record<string, unknown> | null>;
}

/** MQTT monitor tách riêng khỏi AgvControlPage: poll, lọc, tạm dừng và xem JSON. */
export const AgvMqttTracePanel: React.FC<Props> = ({
  id, manufacturer, serialNumber, fetchInboundMessages, fetchOutboundState,
}) => {
  const { t } = useLanguage();
  const [inboundMessages, setInboundMessages] = useState<IInboundMqttMessage[]>([]);
  const [outboundState, setOutboundState] = useState<Record<string, unknown> | null>(null);
  const [modalMessage, setModalMessage] = useState<IInboundMqttMessage | null>(null);
  const [search, setSearch] = useState('');
  const [paused, setPaused] = useState(false);

  const load = useCallback(async () => {
    try {
      const [msgs, state] = await Promise.all([
        fetchInboundMessages(id),
        fetchOutboundState(id),
      ]);
      setInboundMessages(msgs ?? []);
      setOutboundState(state);
    } catch {
      /* interceptor handles toast */
    }
  }, [id, fetchInboundMessages, fetchOutboundState]);

  useEffect(() => {
    if (paused) return;
    let cancelled = false;
    const run = async () => {
      if (cancelled) return;
      await load();
    };
    void run();
    const interval = setInterval(run, INBOUND_POLL_MS);
    return () => { cancelled = true; clearInterval(interval); };
  }, [load, paused]);

  const filteredMessages = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return inboundMessages;
    return inboundMessages.filter((msg) =>
      msg.topicType.toLowerCase().includes(q) ||
      (msg.note ?? '').toLowerCase().includes(q) ||
      msg.payload.toLowerCase().includes(q));
  }, [inboundMessages, search]);

  const modalSafetyActions = modalMessage?.topicType === 'order'
    ? extractDebugSafetyActions(modalMessage.payload)
    : [];

  const allFindings = useMemo(
    () => inboundMessages.flatMap((msg) =>
      (msg.findings ?? []).map((finding) => ({ finding, msg }))),
    [inboundMessages],
  );

  const copyJson = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      message.success('Copied JSON');
    } catch {
      message.warning('Clipboard not available');
    }
  };

  return (
    <SectionCard
      title={<Space><ApiOutlined /> {t('panel.mqttMonitor')}</Space>}
      style={{ marginBottom: 16 }}
      extra={
        <Space size={6}>
          <Tooltip title={paused ? t('panel.resumePolling') : t('panel.pausePolling')}>
            <Button
              size="small"
              type="text"
              icon={paused ? <PlayCircleOutlined /> : <PauseCircleOutlined />}
              onClick={() => setPaused((v) => !v)}
            />
          </Tooltip>
          <Tooltip title={t('panel.refreshNow')}>
            <Button size="small" type="text" icon={<ReloadOutlined />} onClick={() => void load()} />
          </Tooltip>
        </Space>
      }
    >
      <Tabs
        size="small"
        items={[
          {
            key: 'inbound',
            label: (
              <span>
                Inbound <Badge count={inboundMessages.length} size="small" color="var(--primary-color)" />
              </span>
            ),
            children: (
              <>
                <Flex gap={8} align="center" style={{ marginBottom: 10 }}>
                  <Input
                    allowClear
                    size="small"
                    placeholder={t('panel.mqttFilter')}
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                    style={{ flex: 1 }}
                  />
                  <Text type="secondary" style={{ fontSize: 11, whiteSpace: 'nowrap' }}>
                    {paused ? 'PAUSED' : `polls ${INBOUND_POLL_MS / 1000}s`}
                  </Text>
                </Flex>
                <Paragraph type="secondary" style={{ marginBottom: 12, fontSize: 12 }}>
                  Raw order / instantActions payloads ACS publishes to this AGV. Click a message to view its JSON payload.
                </Paragraph>
                {filteredMessages.length === 0 ? (
                  <Empty description="No matching messages" image={Empty.PRESENTED_IMAGE_SIMPLE} />
                ) : (
                  <div style={{ maxHeight: 360, overflowY: 'auto' }}>
                    {filteredMessages.map((msg, index) => (
                      <div
                        key={`${msg.timestamp}-${index}`}
                        onClick={() => setModalMessage(msg)}
                        style={{
                          padding: '8px 10px',
                          marginBottom: 6,
                          borderRadius: 6,
                          cursor: 'pointer',
                          border: '1px solid var(--border-color)',
                        }}
                      >
                        <Space wrap size={4}>
                          <StatusBadge
                            variant={msg.topicType === 'order' ? 'info' : msg.topicType === 'notifications' ? 'warning' : 'neutral'}
                            text={msg.topicType}
                            dot={false}
                          />
                          <StatusBadge
                            variant={msg.accepted ? 'success' : 'error'}
                            text={msg.accepted ? 'ACCEPTED' : 'IGNORED'}
                            dot={false}
                          />
                          <Text type="secondary" style={{ fontSize: 11 }}>{formatTime(msg.timestamp)}</Text>
                        </Space>
                        {msg.note && (
                          <div style={{ marginTop: 4 }}>
                            <Text style={{ fontSize: 12 }}>{msg.note}</Text>
                          </div>
                        )}
                        {(msg.topicType === 'order' || msg.topicType === 'instantActions') && (
                          <div style={{ marginTop: 4 }}>
                            {(msg.findings ?? []).length === 0 ? (
                              <Tag color="green" style={{ marginInlineEnd: 0 }}>VDA5050 2.0 OK</Tag>
                            ) : (
                              <Space wrap size={4}>
                                <Tag color="red" style={{ marginInlineEnd: 0 }}>
                                  {(msg.findings ?? []).length} VDA5050 finding(s)
                                </Tag>
                                {(msg.findings ?? []).map((f, fIndex) => (
                                  <Tooltip key={`${f.ruleId}-${fIndex}`} title={f.message}>
                                    <Tag color={severityColor(f.severity)} style={{ marginInlineEnd: 0 }}>
                                      {f.ruleId}
                                    </Tag>
                                  </Tooltip>
                                ))}
                              </Space>
                            )}
                          </div>
                        )}
                      </div>
                    ))}
                  </div>
                )}
              </>
            ),
          },
          {
            key: 'vda5050',
            label: (
              <span>
                VDA5050 2.0 <Badge count={allFindings.length} size="small" color={allFindings.length > 0 ? '#ff4d4f' : '#52c41a'} showZero />
              </span>
            ),
            children: (
              <>
                <Paragraph type="secondary" style={{ marginBottom: 12, fontSize: 12 }}>
                  Kết quả kiểm tra tự động các order / instantActions ACS gửi xuống AGV này theo luật VDA5050 2.0
                  (orderUpdateId, anchor, released, sequence, edge chain, headerId, action...).
                </Paragraph>
                {allFindings.length === 0 ? (
                  <Empty
                    image={Empty.PRESENTED_IMAGE_SIMPLE}
                    description="Chưa có vi phạm VDA5050 trên các message gần đây"
                  />
                ) : (
                  <div style={{ maxHeight: 360, overflowY: 'auto' }}>
                    {allFindings.map(({ finding, msg }, index) => (
                      <div
                        key={`${msg.timestamp}-${finding.ruleId}-${index}`}
                        style={{
                          padding: '8px 10px',
                          marginBottom: 6,
                          borderRadius: 6,
                          border: '1px solid var(--border-color)',
                        }}
                      >
                        <Space wrap size={4} style={{ marginBottom: 4 }}>
                          <Tag color={severityColor(finding.severity)} style={{ marginInlineEnd: 0 }}>
                            {finding.severity}
                          </Tag>
                          <Text code style={{ fontSize: 11 }}>{finding.ruleId}</Text>
                          <Text type="secondary" style={{ fontSize: 11 }}>{formatTime(msg.timestamp)}</Text>
                          {finding.orderId && (
                            <Text type="secondary" style={{ fontSize: 11 }}>
                              order={finding.orderId}#{finding.orderUpdateId ?? '?'}
                            </Text>
                          )}
                          <Button
                            size="small"
                            type="link"
                            style={{ padding: 0, height: 'auto', fontSize: 11 }}
                            onClick={() => setModalMessage(msg)}
                          >
                            xem payload
                          </Button>
                        </Space>
                        <div><Text style={{ fontSize: 12 }}>{finding.message}</Text></div>
                        {(finding.expected || finding.actual) && (
                          <div style={{ marginTop: 2 }}>
                            <Text type="secondary" style={{ fontSize: 11 }}>
                              expected: {finding.expected ?? '-'} · actual: {finding.actual ?? '-'}
                            </Text>
                          </div>
                        )}
                      </div>
                    ))}
                  </div>
                )}
              </>
            ),
          },
          {
            key: 'outbound',
            label: 'Outbound State',
            children: (
              <Flex vertical gap={8}>
                <Flex justify="space-between" align="center" gap={8}>
                  <Paragraph type="secondary" style={{ marginBottom: 4, fontSize: 12 }}>
                    State payload this AGV publishes to{' '}
                    <Text code style={{ fontSize: 11 }}>
                      uagv/v2/{manufacturer}/{serialNumber}/state
                    </Text>
                  </Paragraph>
                  {outboundState && (
                    <Button
                      size="small"
                      icon={<CopyOutlined />}
                      onClick={() => void copyJson(JSON.stringify(outboundState, null, 2))}
                    >
                      Copy
                    </Button>
                  )}
                </Flex>
                {outboundState ? (
                  <pre style={{
                    margin: 0,
                    maxHeight: 360,
                    overflow: 'auto',
                    background: '#1e1e1e',
                    color: '#d4d4d4',
                    padding: 12,
                    borderRadius: 6,
                    fontSize: 12,
                    lineHeight: 1.45,
                  }}>
                    {JSON.stringify(outboundState, null, 2)}
                  </pre>
                ) : (
                  <Empty description="No state published yet" image={Empty.PRESENTED_IMAGE_SIMPLE} />
                )}
              </Flex>
            ),
          },
        ]}
      />
      <Modal
        open={modalMessage !== null}
        onCancel={() => setModalMessage(null)}
        footer={null}
        width={720}
        title={
          modalMessage && (
            <Space size={6}>
              <StatusBadge
                variant={modalMessage.topicType === 'order' ? 'info' : modalMessage.topicType === 'notifications' ? 'warning' : 'neutral'}
                text={modalMessage.topicType}
                dot={false}
              />
              <StatusBadge
                variant={modalMessage.accepted ? 'success' : 'error'}
                text={modalMessage.accepted ? 'ACCEPTED' : 'IGNORED'}
                dot={false}
              />
              <Text type="secondary" style={{ fontSize: 12 }}>{formatTime(modalMessage.timestamp)}</Text>
            </Space>
          )
        }
      >
        {modalMessage && (
          <>
            <Descriptions size="small" column={1} style={{ marginBottom: 10 }}>
              <Descriptions.Item label="Topic">
                <Text code style={{ fontSize: 11 }}>{modalMessage.topic}</Text>
              </Descriptions.Item>
              {modalMessage.note && <Descriptions.Item label="Note">{modalMessage.note}</Descriptions.Item>}
              {modalSafetyActions.length > 0 && (
                <Descriptions.Item label="Safety actions">
                  <Space wrap>
                    {modalSafetyActions.map((action, index) => (
                      <Tag color="gold" key={`${action.nodeId}-${action.label}-${index}`}>
                        {action.label} @ {action.nodeId}
                      </Tag>
                    ))}
                  </Space>
                </Descriptions.Item>
              )}
              <Descriptions.Item label="Time">{modalMessage.timestamp}</Descriptions.Item>
              {(modalMessage.topicType === 'order' || modalMessage.topicType === 'instantActions') && (
                <Descriptions.Item label="VDA5050 2.0">
                  {(modalMessage.findings ?? []).length === 0 ? (
                    <Tag color="green">OK — không phát hiện vi phạm</Tag>
                  ) : (
                    <ConformanceFindingsList findings={modalMessage.findings ?? []} />
                  )}
                </Descriptions.Item>
              )}
            </Descriptions>
            <Flex justify="flex-end" style={{ marginBottom: 8 }}>
              <Button size="small" icon={<CopyOutlined />} onClick={() => void copyJson(formatJsonPayload(modalMessage.payload))}>
                Copy payload
              </Button>
            </Flex>
            <pre style={{
              margin: 0,
              maxHeight: '55vh',
              overflow: 'auto',
              background: '#1e1e1e',
              color: '#d4d4d4',
              padding: 12,
              borderRadius: 6,
              fontSize: 12,
              lineHeight: 1.45,
            }}>
              {formatJsonPayload(modalMessage.payload)}
            </pre>
          </>
        )}
      </Modal>
    </SectionCard>
  );
};
