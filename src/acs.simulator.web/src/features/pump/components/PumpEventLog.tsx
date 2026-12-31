import React from 'react';
import { Flex, Typography } from 'antd';

const { Text } = Typography;

interface Props { events: string[]; }

/** Event log đơn giản, cuộn dọc, giữ tối đa 50 event backend. */
export const PumpEventLog: React.FC<Props> = ({ events }) => (
  <Flex vertical gap={4} className="pump-event-log">
    {events.length === 0 && <Text type="secondary">No events yet.</Text>}
    {events.map((event, index) => (
      <div key={`${index}-${event}`} className="pump-event-row">{event}</div>
    ))}
  </Flex>
);
