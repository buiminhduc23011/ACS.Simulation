import React from 'react';
import { Button, Result } from 'antd';

interface State {
  error: Error | null;
}

/** Chặn lỗi render của một trang để app shell vẫn dùng được. */
export class ErrorBoundary extends React.Component<React.PropsWithChildren, State> {
  state: State = { error: null };

  static getDerivedStateFromError(error: Error): State {
    return { error };
  }

  componentDidCatch(error: Error, info: React.ErrorInfo) {
    console.error('[UI Error]', error, info.componentStack);
  }

  render() {
    if (this.state.error) {
      return (
        <Result
          status="error"
          title="This page crashed"
          subTitle={this.state.error.message}
          extra={<Button type="primary" onClick={() => this.setState({ error: null })}>Reload page</Button>}
        />
      );
    }
    return this.props.children;
  }
}
