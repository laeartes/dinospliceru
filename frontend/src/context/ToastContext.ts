import { createContext } from 'react'
import type { ApiErrorPayload } from '../api/apiError'

interface ToastContextValue {
    showError: (error: ApiErrorPayload) => void
    showSuccess: (message: string) => void
}

const ToastContext = createContext<ToastContextValue>({
    showError: () => {},
    showSuccess: () => {},
})

export { ToastContext }
export type { ToastContextValue }