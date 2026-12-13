import { useState, useRef, useEffect, type DragEvent, type ChangeEvent, type KeyboardEvent } from 'react'
import type { VideoUploadConfig } from '../api/configApi'
import type { VideoResponse } from '../api/videoApi'
import { formatFileSize } from '../utils/formatFileSize'
import { useVideoUpload } from '../hooks/useVideoUpload'
import { useToast } from '../hooks/useToast'

function getExtension(file: File): string {
  const dotIndex = file.name.lastIndexOf('.')
  if (dotIndex === -1) return ''
  return file.name.slice(dotIndex).toLowerCase()
}

function validateVideoFile(file: File, config: VideoUploadConfig): string | null {
  const acceptedList = config.allowedExtensions.join(', ')
  const ext = getExtension(file)
  if (!ext) {
    return `File has no extension. Accepted: ${acceptedList}`
  }

  // Case-insensitive, matching the backend's OrdinalIgnoreCase comparison
  const allowedExtensions = config.allowedExtensions.map((e) => e.toLowerCase())
  if (!allowedExtensions.includes(ext)) {
    return `Invalid file type. Accepted: ${acceptedList}`
  }

  const allowedContentTypes = config.allowedContentTypes.map((t) => t.toLowerCase())
  if (file.type && !allowedContentTypes.includes(file.type.toLowerCase())) {
    return `Invalid file type. Accepted: ${acceptedList}`
  }

  if (file.size > config.maxFileSizeBytes) {
    return `File too large. Maximum size is ${formatFileSize(config.maxFileSizeBytes)}`
  }

  return null
}

function formatDuration(seconds: number): string {
  const mins = Math.floor(seconds / 60)
  const remainingSecs = Math.floor(seconds % 60)
  return `${mins}:${remainingSecs.toString().padStart(2, '0')}`
}

function formatTimeRemaining(expiresAt?: string | null): string | null {
  if (!expiresAt) return null
  const diffMs = Date.parse(expiresAt) - Date.now()
  if (!Number.isFinite(diffMs) || diffMs <= 0) return 'expiring soon'
  const totalMinutes = Math.floor(diffMs / 60_000)
  const hours = Math.floor(totalMinutes / 60)
  const minutes = totalMinutes % 60
  if (hours >= 1) return `${hours}h left`
  return `${Math.max(1, minutes)}m left`
}

function isEditedVideo(video: VideoResponse, editedVideoIds?: ReadonlySet<string>): boolean {
  if (editedVideoIds?.has(video.id)) return true
  return /_(cut|compressed|converted)\.[^.]+$/i.test(video.fileName) || /segment_\d+/i.test(video.fileName)
}

interface VideoUploaderProps {
  config: VideoUploadConfig
  activeVideo?: VideoResponse | null
  savedVideos?: VideoResponse[]
  editedVideoIds?: ReadonlySet<string>
  onDeleteSavedVideo?: (videoId: string) => Promise<void>
  onFileSelect?: (file: File | null) => void
  onVideoReady?: (video: VideoResponse | null) => void
  onOpenSplicer?: () => void
  isSplicing?: boolean
  onOpenCutter?: () => void
  isCutting?: boolean
  onOpenCompressor?: () => void
  isCompressing?: boolean
  onOpenConverter?: () => void
  isConverting?: boolean
}

function VideoUploader({
  config,
  activeVideo = null,
  savedVideos = [],
  editedVideoIds,
  onDeleteSavedVideo,
  onFileSelect,
  onVideoReady,
  onOpenSplicer,
  isSplicing = false,
  onOpenCutter,
  isCutting = false,
  onOpenCompressor,
  isCompressing = false,
  onOpenConverter,
  isConverting = false,
}: VideoUploaderProps) {
  const [isDragging, setIsDragging] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [selectedFile, setSelectedFile] = useState<File | null>(null)
  const [deletingVideoId, setDeletingVideoId] = useState<string | null>(null)
  const inputRef = useRef<HTMLInputElement>(null)
  const confirmButtonRef = useRef<HTMLButtonElement>(null)
  const browseButtonRef = useRef<HTMLButtonElement>(null)

  const { uploadState, startUpload, selectReadyVideo, reset, retry } = useVideoUpload()
  const { showError } = useToast()

  useEffect(() => {
    if (uploadState.status === 'error' || uploadState.status === 'failed') {
      showError({ error: uploadState.error, code: uploadState.code })
    }
  }, [uploadState, showError])

  useEffect(() => {
    if (uploadState.status === 'ready') {
      onVideoReady?.(uploadState.video)
    } else {
      onVideoReady?.(null)
    }
  }, [uploadState, onVideoReady])

  // Keep Overview synced when another tool panel promotes a job output into the workspace
  useEffect(() => {
    if (uploadState.status === 'ready' && activeVideo && uploadState.video.id !== activeVideo.id) {
      selectReadyVideo(activeVideo)
    }
  }, [activeVideo, uploadState, selectReadyVideo])

  useEffect(() => {
    if (selectedFile) {
      confirmButtonRef.current?.focus()
    }
  }, [selectedFile])

  function handleDragOver(e: DragEvent<HTMLDivElement>) {
    e.preventDefault()
    e.stopPropagation()
  }

  function handleDragEnter(e: DragEvent<HTMLDivElement>) {
    e.preventDefault()
    e.stopPropagation()
    setIsDragging(true)
  }

  function handleDragLeave(e: DragEvent<HTMLDivElement>) {
    e.preventDefault()
    e.stopPropagation()
    setIsDragging(false)
  }

  function handleDrop(e: DragEvent<HTMLDivElement>) {
    e.preventDefault()
    e.stopPropagation()
    setIsDragging(false)
    setError(null)

    const files = e.dataTransfer.files
    if (files.length === 0) return

    if (files.length > 1) {
      setError('Only one file can be uploaded at a time')
      return
    }

    const validationError = validateVideoFile(files[0], config)
    if (validationError) {
      setError(validationError)
      return
    }

    setSelectedFile(files[0])
  }

  function handleFileChange(e: ChangeEvent<HTMLInputElement>) {
    setError(null)
    const file = e.target.files?.[0]
    if (!file) return

    const validationError = validateVideoFile(file, config)
    if (validationError) {
      setError(validationError)
      if (inputRef.current) {
        inputRef.current.value = ''
      }
      return
    }

    setSelectedFile(file)
    if (inputRef.current) {
      inputRef.current.value = ''
    }
  }

  function handleBrowseClick() {
    if (inputRef.current) {
      inputRef.current.value = ''
    }
    inputRef.current?.click()
  }

  function handleConfirm() {
    if (selectedFile) {
      onFileSelect?.(selectedFile)
      void startUpload(selectedFile)
      setSelectedFile(null)
      if (inputRef.current) {
        inputRef.current.value = ''
      }
    }
  }

  function handleChooseDifferent() {
    setSelectedFile(null)
    setError(null)
    if (inputRef.current) {
      inputRef.current.value = ''
    }
    setTimeout(() => {
      browseButtonRef.current?.focus()
    }, 0)
  }

  const activeTools: string[] = []
  if (isCutting) activeTools.push('Cut')
  if (isCompressing) activeTools.push('Compress')
  if (isConverting) activeTools.push('Convert')
  if (isSplicing) activeTools.push('Splice')
  const hasActiveJobs = activeTools.length > 0

  function handleUploadAnother() {
    if (hasActiveJobs) return
    reset()
    onFileSelect?.(null)
    setSelectedFile(null)
    setError(null)
    if (inputRef.current) {
      inputRef.current.value = ''
    }
    setTimeout(() => {
      browseButtonRef.current?.focus()
    }, 0)
  }

  function handleSelectSavedVideo(video: VideoResponse) {
    setError(null)
    setSelectedFile(null)
    onFileSelect?.(null)
    selectReadyVideo(video)
  }

  async function handleDeleteSaved(video: VideoResponse) {
    if (!onDeleteSavedVideo || deletingVideoId) return
    setDeletingVideoId(video.id)
    try {
      await onDeleteSavedVideo(video.id)
    } catch (err: unknown) {
      showError({
        error: err instanceof Error ? err.message : 'Failed to delete saved video',
        code: 'DELETE_VIDEO_FAILED',
      })
    } finally {
      setDeletingVideoId(null)
    }
  }

  function handleKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (uploadState.status !== 'idle') return

    if (!selectedFile) {
      if ((e.key === 'Enter' || e.key === ' ') && e.target === e.currentTarget) {
        e.preventDefault()
        handleBrowseClick()
      }
    } else {
      if (e.key === 'Escape') {
        e.preventDefault()
        handleChooseDifferent()
      }
    }
  }

  const acceptString = [...config.allowedExtensions, ...config.allowedContentTypes].join(',')

  const borderClass = isDragging
    ? 'border-cyber-cyan bg-cyan-50/50'
    : 'border-cyber-border bg-white'

  // If a video is active (uploading, polling, ready, failed, or error)
  if (uploadState.status !== 'idle') {
    return (
      <div
        role="region"
        aria-label="Video processing status"
        className="border-2 border-solid border-cyber-border bg-white p-8 text-center transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan"
      >
        <div className="mb-6 flex items-center justify-between border-b border-cyber-border pb-3 text-xs font-mono text-slate-500">
          <span className="flex items-center gap-1.5 text-cyber-dark">
            <span className="text-cyber-pink" aria-hidden="true">✦</span>
            <span>[ video.splicer // status ]</span>
          </span>
          <span className="text-cyber-pink font-semibold">
            {uploadState.status === 'uploading' && '01 // UPLOADING ( ๑>ᴗ<๑ )'}
            {uploadState.status === 'polling' && '02 // PROCESSING ( •̀_•́ )'}
            {uploadState.status === 'ready' && '03 // READY (｡•̀ᴗ-)✧'}
            {uploadState.status === 'failed' && '04 // FAILED (；´Д｀)'}
            {uploadState.status === 'error' && 'ERROR (×_×)'}
          </span>
        </div>

        {uploadState.status === 'uploading' && (
          <div className="flex flex-col items-center gap-4" aria-live="polite">
            <p className="text-slate-800 font-medium" data-testid="uploading-file-name">
              {uploadState.fileName}
            </p>
            <p className="text-xs font-mono text-slate-500">
              {formatFileSize(uploadState.sizeBytes)}
            </p>

            <div className="w-full max-w-md">
              <div className="flex justify-between text-xs font-mono mb-1 text-slate-600">
                <span>Uploading...</span>
                <span data-testid="upload-progress-percent">{uploadState.progress}%</span>
              </div>
              <div
                role="progressbar"
                aria-valuenow={uploadState.progress}
                aria-valuemin={0}
                aria-valuemax={100}
                aria-label="Upload progress"
                className="h-3 w-full overflow-hidden bg-slate-100 border border-cyber-border"
              >
                <div
                  className="h-full bg-cyber-cyan transition-all duration-200"
                  style={{ width: `${uploadState.progress}%` }}
                />
              </div>
            </div>
            <p className="text-xs font-mono text-slate-400">Please keep this window open (´｡• ᵕ •｡`)</p>
          </div>
        )}

        {uploadState.status === 'polling' && (
          <div className="flex flex-col items-center gap-4" aria-live="polite">
            <svg
              className="h-10 w-10 text-cyber-cyan animate-spin"
              fill="none"
              viewBox="0 0 24 24"
              stroke="currentColor"
              strokeWidth={1.5}
              aria-hidden="true"
            >
              <circle
                className="opacity-25"
                cx="12"
                cy="12"
                r="10"
                stroke="currentColor"
                strokeWidth="4"
              />
              <path
                className="opacity-75"
                fill="currentColor"
                d="M4 12a8 8 0 018-8V0C5.373 0 0 5.373 0 12h4zm2 5.291A7.962 7.962 0 014 12H0c0 3.042 1.135 5.824 3 7.938l3-2.647z"
              />
            </svg>

            <p className="text-slate-800 font-medium" data-testid="processing-file-name">
              {uploadState.fileName}
            </p>
            <div className="inline-flex items-center gap-2 px-3 py-1 bg-amber-50 border border-amber-200 text-amber-800 text-xs font-mono">
              <span className="h-2 w-2 rounded-full bg-amber-500 animate-pulse" />
              <span data-testid="video-processing-status">
                {uploadState.videoStatus === 'Uploaded'
                  ? 'Status: Uploaded (queued for processing...)'
                  : 'Status: Processing (extracting metadata...)'}
              </span>
            </div>
            <p className="text-xs font-mono text-slate-400">
              {uploadState.videoStatus === 'Uploaded'
                ? 'Waiting in queue for media worker...'
                : 'Analyzing frame & stream parameters...'}
            </p>
          </div>
        )}

        {uploadState.status === 'ready' && (
          <div className="flex flex-col items-center gap-4" aria-live="polite">
            <div className="flex h-12 w-12 items-center justify-center rounded-full bg-emerald-100 text-emerald-600">
              <svg className="h-6 w-6" fill="none" viewBox="0 0 24 24" stroke="currentColor" strokeWidth={2}>
                <path strokeLinecap="round" strokeLinejoin="round" d="M4.5 12.75l6 6 9-13.5" />
              </svg>
            </div>

            <p className="text-slate-800 font-semibold text-lg" data-testid="ready-file-name">
              {uploadState.video.fileName}
            </p>

            <div className="inline-flex items-center gap-2 px-3 py-1 bg-emerald-50 border border-emerald-200 text-emerald-800 text-xs font-mono">
              <span className="h-2 w-2 rounded-full bg-emerald-500" />
              <span data-testid="video-ready-status">Status: Ready (｡•̀ᴗ-)✧</span>
            </div>

            <div className="grid w-full max-w-md grid-cols-2 gap-x-6 gap-y-2 border border-cyber-border bg-slate-50 p-4 text-center text-xs font-mono text-slate-600">
              <div>
                <span className="text-slate-400">Size: </span>
                <span className="font-semibold text-slate-700">{formatFileSize(uploadState.video.sizeBytes)}</span>
              </div>
              {uploadState.video.durationSeconds !== null && (
                <div>
                  <span className="text-slate-400">Duration: </span>
                  <span className="font-semibold text-slate-700" data-testid="ready-duration">
                    {formatDuration(uploadState.video.durationSeconds)} ({uploadState.video.durationSeconds.toFixed(1)}s)
                  </span>
                </div>
              )}
              {uploadState.video.resolution && (
                <div>
                  <span className="text-slate-400">Resolution: </span>
                  <span className="font-semibold text-slate-700" data-testid="ready-resolution">
                    {uploadState.video.resolution.width}x{uploadState.video.resolution.height}
                  </span>
                </div>
              )}
              {uploadState.video.codec && (
                <div>
                  <span className="text-slate-400">Codec: </span>
                  <span className="font-semibold text-slate-700" data-testid="ready-codec">
                    {uploadState.video.codec}
                  </span>
                </div>
              )}
            </div>

            <div className="mt-2 grid w-full max-w-md grid-cols-2 gap-3">
              <button
                type="button"
                onClick={onOpenCutter}
                className="inline-flex w-full items-center justify-center gap-2 bg-cyber-pink px-4 py-2.5 font-medium text-white hover:bg-cyber-pink-hover hover:-translate-y-0.5 hover:shadow-[3px_3px_0px_#373b3e] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-pink focus-visible:ring-offset-2 transition-all cursor-pointer"
                data-testid="open-cutter-btn"
              >
                {isCutting ? (
                  <>
                    <span className="h-2 w-2 rounded-full bg-white animate-pulse" aria-hidden="true" />
                    <span>Cut (processing...) ( •̀_•́ ) ✦</span>
                  </>
                ) : (
                  <span>Cut (｡•̀ᴗ-)✧ ✦</span>
                )}
              </button>
              <button
                type="button"
                onClick={onOpenCompressor}
                className="inline-flex w-full items-center justify-center gap-2 bg-cyber-teal px-4 py-2.5 font-medium text-white hover:bg-cyber-cyan hover:text-cyber-dark hover:-translate-y-0.5 hover:shadow-[3px_3px_0px_#373b3e] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-teal focus-visible:ring-offset-2 transition-all cursor-pointer"
                data-testid="open-compressor-btn"
              >
                {isCompressing ? (
                  <>
                    <span className="h-2 w-2 rounded-full bg-white animate-pulse" aria-hidden="true" />
                    <span>Compress (processing...) ( •̀_•́ ) ✦</span>
                  </>
                ) : (
                  <span>Compress (｡•̀ᴗ-)✧ ✦</span>
                )}
              </button>
              <button
                type="button"
                onClick={onOpenConverter}
                className="inline-flex w-full items-center justify-center gap-2 bg-cyber-dark px-4 py-2.5 font-medium text-white hover:bg-slate-700 hover:-translate-y-0.5 hover:shadow-[3px_3px_0px_#86cecb] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-dark focus-visible:ring-offset-2 transition-all cursor-pointer"
                data-testid="open-converter-btn"
              >
                {isConverting ? (
                  <>
                    <span className="h-2 w-2 rounded-full bg-cyber-cyan animate-pulse" aria-hidden="true" />
                    <span>Convert (processing...) ( •̀_•́ ) ✦</span>
                  </>
                ) : (
                  <span>Convert (｡•̀ᴗ-)✧ ✦</span>
                )}
              </button>
              <button
                type="button"
                onClick={onOpenSplicer}
                className="inline-flex w-full items-center justify-center gap-2 bg-cyber-cyan px-4 py-2.5 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white hover:-translate-y-0.5 hover:shadow-[3px_3px_0px_#373b3e] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-all cursor-pointer"
                data-testid="open-splicer-btn"
              >
                {isSplicing ? (
                  <>
                    <span className="h-2 w-2 rounded-full bg-cyber-dark animate-pulse" aria-hidden="true" />
                    <span>Splice (processing...) ( •̀_•́ ) ✦</span>
                  </>
                ) : (
                  <span>Splice (｡•̀ᴗ-)✧ ✦</span>
                )}
              </button>
            </div>

            <button
              type="button"
              onClick={handleUploadAnother}
              disabled={hasActiveJobs}
              aria-describedby={hasActiveJobs ? 'active-jobs-guard-msg' : undefined}
              className="mt-1 border border-cyber-border px-4 py-1.5 font-mono text-xs text-slate-600 hover:border-slate-400 hover:text-cyber-dark disabled:border-slate-200 disabled:bg-slate-100 disabled:text-slate-400 disabled:opacity-60 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan transition-colors cursor-pointer"
              data-testid="upload-another-btn"
            >
              {savedVideos.length > 0 ? 'Switch / Upload another video ✦' : 'Upload another video ✦'}
            </button>

            {hasActiveJobs && (
              <p
                id="active-jobs-guard-msg"
                role="status"
                aria-live="polite"
                className="inline-flex items-center gap-2 border border-amber-200 bg-amber-50 px-3 py-1.5 font-mono text-xs text-amber-800"
                data-testid="active-jobs-guard-msg"
              >
                <span className="h-2 w-2 rounded-full bg-cyber-pink animate-pulse" aria-hidden="true" />
                <span>
                  Hold on! Finish active {activeTools.length === 1 ? 'job' : 'jobs'} before replacing video: {activeTools.join(', ')} (｡•́︿•̀｡)
                </span>
              </p>
            )}
          </div>
        )}

        {uploadState.status === 'failed' && (
          <div className="flex flex-col items-center gap-4" aria-live="assertive">
            <div className="flex h-12 w-12 items-center justify-center rounded-full bg-red-100 text-red-600">
              <svg className="h-6 w-6" fill="none" viewBox="0 0 24 24" stroke="currentColor" strokeWidth={2}>
                <path strokeLinecap="round" strokeLinejoin="round" d="M6 18L18 6M6 6l12 12" />
              </svg>
            </div>

            <p className="text-slate-800 font-medium" data-testid="failed-file-name">
              {uploadState.fileName}
            </p>

            <div className="inline-flex items-center gap-2 px-3 py-1 bg-red-50 border border-red-200 text-red-800 text-xs font-mono" role="alert">
              <span className="h-2 w-2 rounded-full bg-red-500" />
              <span data-testid="video-failed-status">Status: Failed (；´Д｀)</span>
            </div>

            <p className="text-sm text-red-600 font-mono">{uploadState.error}</p>

            <div className="flex gap-3 mt-2">
              <button
                type="button"
                onClick={retry}
                className="bg-cyber-cyan px-4 py-2 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-colors"
                data-testid="retry-btn"
              >
                Retry ( -_ -)
              </button>
              <button
                type="button"
                onClick={handleUploadAnother}
                className="border border-cyber-border px-4 py-2 text-cyber-dark hover:border-cyber-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-slate-400 focus-visible:ring-offset-2 transition-colors"
                data-testid="upload-another-btn"
              >
                Choose another file
              </button>
            </div>
          </div>
        )}

        {uploadState.status === 'error' && (
          <div className="flex flex-col items-center gap-4" aria-live="assertive">
            <div className="flex h-12 w-12 items-center justify-center rounded-full bg-red-100 text-red-600">
              <svg className="h-6 w-6" fill="none" viewBox="0 0 24 24" stroke="currentColor" strokeWidth={2}>
                <path strokeLinecap="round" strokeLinejoin="round" d="M12 9v3.75m9-.75a9 9 0 11-18 0 9 9 0 0118 0zm-9 3.75h.008v.008H12v-.008z" />
              </svg>
            </div>

            <p className="text-slate-800 font-medium">{uploadState.fileName}</p>

            <p className="text-sm text-red-600 font-mono" role="alert" data-testid="upload-error-message">
              <span className="mr-1" aria-hidden="true">(；´Д｀)</span>
              {uploadState.error}
            </p>

            <div className="flex gap-3 mt-2">
              <button
                type="button"
                onClick={retry}
                className="bg-cyber-cyan px-4 py-2 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-colors"
                data-testid="retry-btn"
              >
                Retry ( -_ -)
              </button>
              <button
                type="button"
                onClick={handleUploadAnother}
                className="border border-cyber-border px-4 py-2 text-cyber-dark hover:border-cyber-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-slate-400 focus-visible:ring-offset-2 transition-colors"
                data-testid="upload-another-btn"
              >
                Choose another file
              </button>
            </div>
          </div>
        )}
      </div>
    )
  }

  return (
    <div
      role="region"
      aria-label="Video uploader"
      tabIndex={selectedFile ? -1 : 0}
      className={`border-2 border-solid ${borderClass} relative p-8 text-center transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan`}
      onDragOver={handleDragOver}
      onDragEnter={handleDragEnter}
      onDragLeave={handleDragLeave}
      onDrop={handleDrop}
      onKeyDown={handleKeyDown}
    >
      <input
        ref={inputRef}
        type="file"
        accept={acceptString}
        className="sr-only"
        tabIndex={-1}
        data-testid="file-input"
        multiple={false}
        onChange={handleFileChange}
      />

      <div className="mb-6 flex items-center justify-between border-b border-cyber-border pb-3 text-xs font-mono text-slate-500">
        <span className="flex items-center gap-1.5 text-cyber-dark">
          <span className="text-cyber-pink" aria-hidden="true">✦</span>
          <span>[ video.splicer // uploader ]</span>
        </span>
        <span className="text-cyber-pink font-semibold">01 // READY (｡•̀ᴗ-)✧</span>
      </div>

      {selectedFile ? (
        <div className="flex flex-col items-center gap-3" aria-live="polite">
          <svg
            className="h-10 w-10 text-cyber-cyan"
            fill="none"
            viewBox="0 0 24 24"
            stroke="currentColor"
            strokeWidth={1.5}
            aria-hidden="true"
          >
            <path
              strokeLinecap="round"
              strokeLinejoin="round"
              d="M15.75 10.5l4.72-4.72a.75.75 0 011.28.53v11.38a.75.75 0 01-1.28.53l-4.72-4.72M4.5 18.75h9a2.25 2.25 0 002.25-2.25v-9a2.25 2.25 0 00-2.25-2.25h-9A2.25 2.25 0 002.25 7.5v9a2.25 2.25 0 002.25 2.25z"
            />
          </svg>

          <p className="text-slate-800 font-medium" data-testid="file-name">
            {selectedFile.name}
          </p>
          <p className="text-sm text-slate-500 font-mono" data-testid="file-size">
            {formatFileSize(selectedFile.size)} ✦
          </p>

          <div className="mt-2 flex gap-3">
            <button
              ref={confirmButtonRef}
              type="button"
              onClick={handleConfirm}
              className="bg-cyber-cyan px-4 py-2 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-colors"
              data-testid="confirm-upload"
            >
              Upload ✦
            </button>
            <button
              type="button"
              onClick={handleChooseDifferent}
              className="border border-cyber-border px-4 py-2 text-cyber-dark hover:border-cyber-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-slate-400 focus-visible:ring-offset-2 transition-colors"
              data-testid="choose-different"
            >
              Choose different (• ◡•)
            </button>
          </div>
        </div>
      ) : (
        <>
          <div className="flex flex-col items-center gap-3">
            <svg
              className="h-10 w-10 text-cyber-cyan"
              fill="none"
              viewBox="0 0 24 24"
              stroke="currentColor"
              strokeWidth={1.5}
              aria-hidden="true"
            >
              <path
                strokeLinecap="round"
                strokeLinejoin="round"
                d="M3 16.5v2.25A2.25 2.25 0 005.25 21h13.5A2.25 2.25 0 0021 18.75V16.5m-13.5-9L12 3m0 0l4.5 4.5M12 3v13.5"
              />
            </svg>

            <p className="text-slate-800 font-medium">
              Drag & drop your video here <span className="text-cyber-pink font-mono">(｡•̀ᴗ-)✧</span>
            </p>
            <p className="text-sm text-slate-500 font-mono">or</p>

            <button
              ref={browseButtonRef}
              type="button"
              onClick={handleBrowseClick}
              className="bg-cyber-cyan px-4 py-2 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan focus-visible:ring-offset-2 transition-colors"
            >
              Browse files ✦
            </button>

            <p className="text-xs text-slate-400 font-mono">
              Accepted: {config.allowedExtensions.join(', ')} &middot; Max size: {formatFileSize(config.maxFileSizeBytes)} (´｡• ᵕ •｡`)
            </p>
          </div>

          {error && (
            <p className="mt-3 text-sm text-red-600 font-mono" role="alert" aria-live="assertive">
              <span className="mr-1" aria-hidden="true">(；´Д｀)</span>
              {error}
            </p>
          )}

          {savedVideos.length > 0 && (
            <section
              aria-label="My saved videos"
              className="mt-6 border-t border-dashed border-cyber-border pt-5 text-left"
              data-testid="saved-videos-section"
            >
              <div className="mb-3 flex items-center justify-between font-mono text-xs text-slate-500">
                <span className="flex items-center gap-1.5 font-semibold text-cyber-dark">
                  <span className="text-cyber-pink" aria-hidden="true">♡</span>
                  <span>My Saved Videos (48h)</span>
                </span>
                <span className="text-slate-400">
                  {savedVideos.length} {savedVideos.length === 1 ? 'clip' : 'clips'} (｡•̀ᴗ-)✧
                </span>
              </div>
              <ul className="space-y-2" data-testid="saved-videos-list">
                {savedVideos.map((video) => {
                  const timeLeft = formatTimeRemaining(video.expiresAt)
                  const isReady = video.status === 'Ready'
                  const isDeleting = deletingVideoId === video.id
                  const isEdited = isEditedVideo(video, editedVideoIds)
                  return (
                    <li
                      key={video.id}
                      className="flex flex-wrap items-center justify-between gap-2 border border-cyber-border bg-slate-50/70 px-3 py-2 font-mono text-xs"
                      data-testid={`saved-video-item-${video.id}`}
                    >
                      <div className="min-w-0 flex-1">
                        <div className="flex items-center gap-1.5 min-w-0">
                          <p className="truncate font-semibold text-slate-800">{video.fileName}</p>
                          {isEdited && (
                            <span
                              className="shrink-0 border border-cyber-pink/40 bg-cyber-pink/10 px-1.5 py-0.5 text-[10px] font-semibold text-cyber-pink"
                              data-testid={`saved-video-edited-${video.id}`}
                            >
                              edited ✦
                            </span>
                          )}
                        </div>
                        <p className="text-[11px] text-slate-500">
                          {formatFileSize(video.sizeBytes)}
                          {video.durationSeconds !== null && ` · ${formatDuration(video.durationSeconds)}`}
                          {video.resolution && ` · ${video.resolution.width}x${video.resolution.height}`}
                          {timeLeft && ` · ${timeLeft}`}
                        </p>
                      </div>
                      <div className="flex items-center gap-1.5">
                        <button
                          type="button"
                          disabled={!isReady || isDeleting}
                          onClick={() => handleSelectSavedVideo(video)}
                          className="bg-cyber-cyan px-3 py-1 font-medium text-cyber-dark hover:bg-cyber-cyan-hover hover:text-white disabled:opacity-50 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-cyan transition-colors cursor-pointer"
                          data-testid={`resume-saved-video-${video.id}`}
                        >
                          {isReady ? 'Open ✦' : video.status}
                        </button>
                        {onDeleteSavedVideo && (
                          <button
                            type="button"
                            disabled={isDeleting}
                            onClick={() => void handleDeleteSaved(video)}
                            aria-label={`Delete ${video.fileName}`}
                            className="border border-cyber-border bg-white px-2 py-1 text-slate-500 hover:border-red-400 hover:text-red-600 disabled:opacity-50 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-cyber-pink transition-colors cursor-pointer"
                            data-testid={`delete-saved-video-${video.id}`}
                          >
                            ✕
                          </button>
                        )}
                      </div>
                    </li>
                  )
                })}
              </ul>
            </section>
          )}
        </>
      )}
    </div>
  )
}

export default VideoUploader
