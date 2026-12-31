import React from 'react';
import { Button, Result } from 'antd';

interface State {
  error: Error | null;
}

function isChunkLoadError(message: string): boolean {
  return /Failed to fetch dynamically imported module|Importing a module script failed|Loading chunk/i.test(message);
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

  private reload = () => {
    if (this.state.error && isChunkLoadError(this.state.error.message)) {
      window.location.reload();
      return;
    }
    this.setState({ error: null });
  };

  render() {
    if (this.state.error) {
      const chunkError = isChunkLoadError(this.state.error.message);
      return (
        <Result
          status={chunkError ? 'warning' : 'error'}
          title={chunkError ? 'Application was updated' : 'This page crashed'}
          subTitle={chunkError
            ? 'A newer version is available. Reload the page to load the latest assets.'
            : this.state.error.message}
          extra={<Button type="primary" onClick={this.reload}>Reload page</Button>}
        />
      );
    }
    return this.props.children;
  }
}
