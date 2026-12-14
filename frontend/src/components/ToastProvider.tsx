import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import type { ApiErrorPayload } from '../api/apiError'
import { ToastContext, type ToastContextValue } from '../context/ToastContext'
import Toast from './Toast'

const AUTO_DISMISS_MS = 6000
const MAX_VISIBLE_TOASTS = 3

type NewToastItem =
    | { variant: 'error'; error: ApiErrorPayload }
    | { variant: 'success'; message: string }

type ToastItem = NewToastItem & { id: number }

interface ToastProviderProps {
    children: ReactNode
}

function ToastProvider({ children }: ToastProviderProps) {
    const [toasts, setToasts] = useState<ToastItem[]>([])
    const nextIdRef = useRef(0)
    const timersRef = useRef(new Map<number, ReturnType<typeof setTimeout>>())

    const dismiss = useCallback((id: number) => {
        const timer = timersRef.current.get(id)
        if (timer) {
            clearTimeout(timer)
            timersRef.current.delete(id)
        }
        setToasts((current) => current.filter((toast) => toast.id !== id))
    }, [])

    const enqueue = useCallback(
        (item: NewToastItem) => {
            nextIdRef.current += 1
            const id = nextIdRef.current
            const nextToast: ToastItem = { ...item, id }
            setToasts((current) => [...current, nextToast].slice(-MAX_VISIBLE_TOASTS))
            timersRef.current.set(
                id,
                setTimeout(() => dismiss(id), AUTO_DISMISS_MS)
            )
        },
        [dismiss]
    )

    const showError = useCallback(
        (error: ApiErrorPayload) => {
            enqueue({ variant: 'error', error })
        },
        [enqueue]
    )

    const showSuccess = useCallback(
        (message: string) => {
            enqueue({ variant: 'success', message })
        },
        [enqueue]
    )

    useEffect(() => {
        const timers = timersRef.current
        return () => {
            timers.forEach((timer) => clearTimeout(timer))
            timers.clear()
        }
    }, [])

    const value = useMemo<ToastContextValue>(() => ({ showError, showSuccess }), [showError, showSuccess])

    return (
        <ToastContext.Provider value={value}>
            {children}
            <div
                aria-label="Notifications"
                className="pointer-events-none fixed bottom-4 right-4 z-50 flex w-[calc(100%-2rem)] max-w-sm flex-col gap-2"
                data-testid="toast-region"
            >
                {toasts.map((toast) => (
                    <Toast
                        key={toast.id}
                        error={toast.variant === 'error' ? toast.error : undefined}
                        successMessage={toast.variant === 'success' ? toast.message : undefined}
                        onDismiss={() => dismiss(toast.id)}
                    />
                ))}
            </div>
        </ToastContext.Provider>
    )
}

export default ToastProvider