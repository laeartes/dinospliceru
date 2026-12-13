import type { ApiErrorPayload } from '../api/apiError'

interface ToastProps {
    error?: ApiErrorPayload
    successMessage?: string
    onDismiss: () => void
}

function Toast({ error, successMessage, onDismiss }: ToastProps) {
    const isSuccess = Boolean(successMessage && !error)

    return (
        <div
            role={isSuccess ? 'status' : 'alert'}
            aria-live={isSuccess ? 'polite' : 'assertive'}
            className={`pointer-events-auto flex w-full items-start gap-3 border-2 border-l-4 border-cyber-border bg-white p-4 text-left shadow-md ${
                isSuccess ? 'border-l-cyber-cyan' : 'border-l-cyber-pink'
            }`}
            data-testid="toast"
        >
            <span
                className={`font-mono text-sm ${isSuccess ? 'text-cyber-teal' : 'text-cyber-pink'}`}
                aria-hidden="true"
            >
                {isSuccess ? '(｡•̀ᴗ-)✧' : '(；´Д｀)'}
            </span>
            <div className="min-w-0 flex-1">
                <p className="text-sm text-cyber-dark break-words" data-testid="toast-message">
                    {isSuccess ? successMessage : error?.error}
                </p>
                {!isSuccess && error?.code && (
                    <p className="mt-1 font-mono text-xs text-slate-400" data-testid="toast-code">
                        {error.code}
                    </p>
                )}
            </div>
            <button
                type="button"
                onClick={onDismiss}
                aria-label="Dismiss notification"
                className="font-mono text-xs text-slate-400 hover:text-cyber-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan cursor-pointer"
            >
                ✕
            </button>
        </div>
    )
}

export default Toast