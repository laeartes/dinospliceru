import { useState, useEffect, type FormEvent } from 'react'
import type { VideoResponse } from '../api/videoApi'
import {
  getCompressionDownloadUrl,
  type EncodingPresetOption,
  type OutputContainerFormat,
} from '../api/compressionApi'
import { useCompressionJob } from '../hooks/useCompressionJob'
import { useJobPromotion } from '../hooks/useJobPromotion'
import { useToast } from '../hooks/useToast'
import { formatFileSize } from '../utils/formatFileSize'
import { formatTimestamp } from '../utils/cutValidation'
import {
  OUTPUT_FORMAT_OPTIONS,
  getCompatibleCodec,
} from '../utils/compressionValidation'

interface ConvertPanelProps {
  video: VideoResponse
  onBack?: () => void
  onConvertingChange?: (isConverting: boolean) => void
  onUseInWorkspace?: (video: VideoResponse) => void
  onSavedVideoAdded?: (video: VideoResponse) => void
  canPromoteToWorkspace?: boolean
}

type QualityMode = 'fast' | 'balanced' | 'high'

const QUALITY_MODES: ReadonlyArray<{
  id: QualityMode
  label: string
  hint: string
  preset: EncodingPresetOption
  h264Crf: number
  vp9Crf: number
}> = [
  { id: 'fast', label: 'Fast', hint: 'Quickest export', preset: 'Fast', h264Crf: 26, vp9Crf: 34 },
  { id: 'balanced', label: 'Balanced', hint: 'Recommended (｡•̀ᴗ-)✧', preset: 'Medium', h264Crf: 23, vp9Crf: 31 },
  { id: 'high', label: 'High Quality', hint: 'Best visual fidelity', preset: 'Slow', h264Crf: 18, vp9Crf: 24 },
]

function getDefaultTargetFormat(fileName: string): OutputContainerFormat {
  const lower = fileName.toLowerCase()
  if (lower.endsWith('.mp4')) return 'Webm'
  return 'Mp4'
}

function getConvertedFileName(outputFileName: string | null, format: OutputContainerFormat): string {
  if (!outputFileName) return `converted.${format.toLowerCase()}`
  return outputFileName.replace(/_compressed(\.[^.]+)$/i, '_converted$1')
}

export default function ConvertPanel({
  video,
  onBack,
  onConvertingChange,
  onUseInWorkspace,
  onSavedVideoAdded,
  canPromoteToWorkspace = true,
}: ConvertPanelProps) {
  const [format, setFormat] = useState<OutputContainerFormat>(() =>
    getDefaultTargetFormat(video.fileName)
  )
  const [qualityMode, setQualityMode] = useState<QualityMode>('balanced')

  const { compressionState, startCompression, reset, retry } = useCompressionJob(video.id)
  const { showError } = useToast()
  const { isPromoting, isAutoSaved, promoteToWorkspace } = useJobPromotion({
    jobType: 'compression',
    jobId: compressionState.status === 'ready' ? compressionState.job.jobId : null,
    isReady: compressionState.status === 'ready',
    autoSave: Boolean(onSavedVideoAdded),
    onSavedVideoAdded,
    onUseInWorkspace,
  })

  useEffect(() => {
    if (compressionState.status === 'error' || compressionState.status === 'failed') {
      showError({ error: compressionState.error, code: compressionState.code })
    }
  }, [compressionState, showError])

  const isConverting =
    compressionState.status === 'triggering' || compressionState.status === 'polling'

  useEffect(() => {
    onConvertingChange?.(isConverting)
  }, [isConverting, onConvertingChange])

  useEffect(() => () => onConvertingChange?.(false), [onConvertingChange])

  const selectedFormat =
    OUTPUT_FORMAT_OPTIONS.find((option) => option.value === format) ?? OUTPUT_FORMAT_OPTIONS[0]
  const selectedQuality =
    QUALITY_MODES.find((mode) => mode.id === qualityMode) ?? QUALITY_MODES[1]

  function handleSubmit(e: FormEvent) {
    e.preventDefault()
    const videoCodec = getCompatibleCodec(format)
    const crf = videoCodec === 'Vp9' ? selectedQuality.vp9Crf : selectedQuality.h264Crf

    void startCompression({
      format,
      videoCodec,
      crf,
      targetWidth: null,
      targetHeight: null,
      audioBitrateKbps: 128,
      targetSizeBytes: null,
      preset: selectedQuality.preset,
    })
  }

  const progressPercent =
    compressionState.status === 'polling'
      ? Math.min(100, Math.max(0, compressionState.job.progressPercent ?? 0))
      : 0

  return (
    <section
      role="region"
      aria-label="Convert video format and download"
      className="border-2 border-solid border-cyber-border bg-white p-8 text-center transition-colors"
      data-testid="convert-panel"
    >
      {onBack && (
        <div className="mb-4 flex items-center justify-between border-b border-dashed border-cyber-border/80 pb-3">
          <button
            type="button"
            onClick={onBack}
            className="inline-flex items-center gap-1.5 border border-cyber-border bg-slate-50 px-3 py-1 font-mono text-xs text-cyber-dark hover:border-cyber-dark hover:bg-slate-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan transition-colors cursor-pointer"
            data-testid="convert-back-btn"
          >
            ← Back (• ◡•)
          </button>
          <div className="flex items-center gap-2 font-mono text-xs text-slate-500 truncate max-w-xs sm:max-w-md">
            <span className="text-slate-400">Source:</span>
            <span className="font-semibold text-slate-700 truncate">{video.fileName}</span>
            <span className="text-slate-400">({formatFileSize(video.sizeBytes)})</span>
          </div>
        </div>
      )}

      <div className="mb-6 flex items-center justify-between border-b border-cyber-border pb-3 text-xs font-mono text-slate-500">
        <span className="flex items-center gap-1.5 text-cyber-dark">
          <span className="text-cyber-pink" aria-hidden="true">✦</span>
          <span>[ video.splicer // convert ]</span>
        </span>
        <span className="text-cyber-pink font-semibold">
          {compressionState.status === 'idle' && '01 // FORMAT (｡•̀ᴗ-)✧'}
          {(compressionState.status === 'triggering' || compressionState.status === 'polling') &&
            '02 // CONVERTING ( •̀_•́ )'}
          {compressionState.status === 'ready' && '03 // READY (｡•̀ᴗ-)✧'}
          {compressionState.status === 'failed' && '04 // FAILED (；´Д｀)'}
          {compressionState.status === 'error' && 'ERROR (×_×)'}
        </span>
      </div>

      {compressionState.status === 'idle' && (
        <form
          onSubmit={handleSubmit}
          className="flex flex-col items-center gap-5"
          data-testid="convert-form"
        >
          <div className="w-full max-w-md text-left">
            <p className="mb-2 block text-xs font-mono uppercase tracking-wide text-slate-600">
              1. Target Format:
            </p>
            <div className="grid grid-cols-2 sm:grid-cols-3 gap-2" role="radiogroup" aria-label="Target format">
              {OUTPUT_FORMAT_OPTIONS.map((option) => {
                const isSelected = format === option.value
                return (
                  <button
                    key={option.value}
                    type="button"
                    role="radio"
                    aria-checked={isSelected}
                    onClick={() => setFormat(option.value)}
                    className={`border px-3 py-2 text-left font-mono focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan transition-colors cursor-pointer ${
                      isSelected
                        ? 'border-cyber-cyan bg-cyber-cyan/15 text-cyber-dark font-bold'
                        : 'border-cyber-border bg-white text-slate-600 hover:border-slate-400'
                    }`}
                    data-testid={`convert-format-${option.value.toLowerCase()}`}
                  >
                    <span className="block text-sm">{option.label}</span>
                    <span className="block text-[11px] font-normal text-slate-500">
                      {option.codecLabel}
                    </span>
                  </button>
                )
              })}
            </div>
          </div>

          <div className="w-full max-w-md text-left">
            <p className="mb-2 block text-xs font-mono uppercase tracking-wide text-slate-600">
              2. Quality / Speed:
            </p>
            <div className="grid grid-cols-3 gap-2" role="radiogroup" aria-label="Conversion quality">
              {QUALITY_MODES.map((mode) => {
                const isSelected = qualityMode === mode.id
                return (
                  <button
                    key={mode.id}
                    type="button"
                    role="radio"
                    aria-checked={isSelected}
                    onClick={() => setQualityMode(mode.id)}
                    className={`border px-2.5 py-2 text-left font-mono focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-pink transition-colors cursor-pointer ${
                      isSelected
                        ? 'border-cyber-pink bg-cyber-pink/10 text-cyber-dark font-bold'
                        : 'border-cyber-border bg-white text-slate-600 hover:border-slate-400'
                    }`}
                    data-testid={`convert-quality-${mode.id}`}
                  >
                    <span className="block text-xs">{mode.label}</span>
                    <span className="block text-[10px] font-normal text-slate-500">{mode.hint}</span>
                  </button>
                )
              })}
            </div>
          </div>

          <div
            className="w-full max-w-md border border-dashed border-cyber-border bg-slate-50/80 px-3 py-2 text-left font-mono text-[11px] text-slate-600"
            data-testid="convert-summary"
          >
            <span className="text-cyber-pink font-semibold mr-1" aria-hidden="true">✦</span>
            <span>
              {selectedFormat.label} ({selectedFormat.codecLabel}) &middot; {selectedQuality.label} &middot; Original resolution &middot; 128 kbps audio
            </span>
          </div>

          <button
            type="submit"
            className="bg-cyber-cyan px-6 py-2.5 font-mono text-sm font-semibold text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white hover:-translate-y-0.5 hover:shadow-[3px_3px_0px_#373b3e] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-all cursor-pointer"
            data-testid="convert-submit-btn"
          >
            Convert to {selectedFormat.label} (｡•̀ᴗ-)✧ ✦
          </button>
        </form>
      )}

      {(compressionState.status === 'triggering' || compressionState.status === 'polling') && (
        <div className="flex flex-col items-center gap-4 py-4" aria-live="polite" data-testid="convert-progress-view">
          <p className="font-mono text-sm text-cyber-dark">
            {compressionState.status === 'triggering'
              ? `Starting ${selectedFormat.label} conversion...`
              : `Converting to ${selectedFormat.label} (${progressPercent}%)`}
          </p>
          <div
            role="progressbar"
            aria-valuenow={progressPercent}
            aria-valuemin={0}
            aria-valuemax={100}
            aria-label="Conversion progress"
            className="h-3 w-full max-w-md overflow-hidden border border-cyber-border bg-slate-100"
          >
            <div
              className="h-full bg-cyber-cyan transition-all duration-300"
              style={{ width: `${progressPercent}%` }}
            />
          </div>
          <p className="font-mono text-xs text-slate-500">
            {selectedFormat.label} &middot; {selectedFormat.codecLabel} &middot; {selectedQuality.label}
          </p>
        </div>
      )}

      {compressionState.status === 'ready' && (() => {
        const displayFileName = getConvertedFileName(
          compressionState.job.outputFileName,
          compressionState.job.format
        )
        return (
        <div className="flex flex-col items-center gap-4 py-2" aria-live="polite" data-testid="convert-ready-view">
          <div className="flex h-12 w-12 items-center justify-center rounded-full bg-emerald-100 text-emerald-600">
            <svg className="h-6 w-6" fill="none" viewBox="0 0 24 24" stroke="currentColor" strokeWidth={2}>
              <path strokeLinecap="round" strokeLinejoin="round" d="M4.5 12.75l6 6 9-13.5" />
            </svg>
          </div>

          <p className="text-slate-800 font-semibold text-lg">Conversion Complete! (｡•̀ᴗ-)✧</p>

          <div className="inline-flex items-center gap-2 border border-emerald-200 bg-emerald-50 px-3 py-1 font-mono text-xs text-emerald-800">
            <span className="h-2 w-2 rounded-full bg-emerald-500" />
            <span>Converted to {compressionState.job.format.toUpperCase()} (｡•̀ᴗ-)✧</span>
          </div>

          <div className="w-full max-w-md border border-cyber-border bg-slate-50 p-4 text-left font-mono text-xs text-slate-600 space-y-2">
            <div className="flex justify-between gap-2">
              <span className="text-slate-400">File:</span>
              <span className="font-semibold text-cyber-dark truncate" data-testid="convert-output-filename">
                {displayFileName}
              </span>
            </div>
            {compressionState.job.outputSizeBytes !== null && (
              <div className="flex justify-between gap-2">
                <span className="text-slate-400">Size:</span>
                <span className="font-semibold text-cyber-dark">
                  {formatFileSize(compressionState.job.outputSizeBytes)}
                </span>
              </div>
            )}
            {compressionState.job.outputDurationSeconds !== null && (
              <div className="flex justify-between gap-2">
                <span className="text-slate-400">Duration:</span>
                <span className="font-semibold text-cyber-dark">
                  {formatTimestamp(compressionState.job.outputDurationSeconds)}
                </span>
              </div>
            )}
          </div>

          <div className="mt-2 flex flex-wrap items-center justify-center gap-3">
            <a
              href={getCompressionDownloadUrl(compressionState.job.jobId)}
              download={displayFileName}
              className="bg-cyber-cyan px-5 py-2 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-colors"
              data-testid="convert-download-link"
            >
              Download {compressionState.job.format.toUpperCase()} ⤓ ✦
            </a>
            {onUseInWorkspace && (
              <button
                type="button"
                onClick={() => void promoteToWorkspace()}
                disabled={isPromoting || !canPromoteToWorkspace}
                title={!canPromoteToWorkspace ? 'Finish other active jobs before switching workspace video' : undefined}
                className="bg-cyber-pink px-5 py-2 font-medium text-white hover:bg-cyber-pink-hover hover:-translate-y-0.5 hover:shadow-[3px_3px_0px_#373b3e] disabled:opacity-50 disabled:cursor-not-allowed disabled:hover:translate-y-0 disabled:hover:shadow-none focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-pink focus-visible:ring-offset-2 transition-all cursor-pointer"
                data-testid="convert-use-in-workspace-btn"
              >
                {isPromoting ? 'Loading... ( •̀_•́ )' : 'Use in Workspace ✦'}
              </button>
            )}
            <button
              type="button"
              onClick={reset}
              className="border border-cyber-border bg-white px-4 py-2 font-medium text-cyber-dark hover:border-cyber-pink hover:bg-cyber-pink/10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-pink focus-visible:ring-offset-2 transition-colors cursor-pointer"
              data-testid="convert-another-btn"
            >
              Convert another format
            </button>
          </div>
          {isAutoSaved && (
            <p className="text-[11px] font-mono text-slate-400" data-testid="convert-autosaved-hint">
              Saved to My Saved Videos ♡
            </p>
          )}
        </div>
        )
      })()}

      {(compressionState.status === 'failed' || compressionState.status === 'error') && (
        <div className="flex flex-col items-center gap-4" aria-live="assertive" data-testid="convert-error-view">
          <p className="font-mono text-sm text-red-600" role="alert">
            {compressionState.error}
          </p>
          <div className="flex gap-3">
            <button
              type="button"
              onClick={retry}
              className="bg-cyber-cyan px-4 py-2 font-mono text-xs font-semibold text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white transition-colors cursor-pointer"
              data-testid="convert-retry-btn"
            >
              Retry ( -_ -)
            </button>
            <button
              type="button"
              onClick={reset}
              className="border border-cyber-border px-4 py-2 font-mono text-xs text-cyber-dark hover:border-cyber-dark transition-colors cursor-pointer"
              data-testid="convert-reset-btn"
            >
              Back to settings
            </button>
          </div>
        </div>
      )}
    </section>
  )
}
