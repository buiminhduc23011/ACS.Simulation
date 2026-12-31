import axios from 'axios';

/** Lấy message lỗi thân thiện từ response của backend (ProblemDetails hoặc { message }). */
export function getApiErrorMessage(error: unknown, fallback = 'Request failed'): string {
  if (axios.isAxiosError(error)) {
    const data = error.response?.data as { message?: string; title?: string; error?: { message?: string } } | undefined;
    return data?.message ?? data?.error?.message ?? data?.title ?? error.message ?? fallback;
  }
  return error instanceof Error ? error.message : fallback;
}
