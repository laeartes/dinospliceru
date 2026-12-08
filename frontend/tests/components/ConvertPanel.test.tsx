import { render, screen, fireEvent } from '@testing-library/react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import ConvertPanel from '../../src/components/ConvertPanel'
import type { VideoResponse } from '../../src/api/videoApi'
import type { CompressionJobState } from '../../src/hooks/useCompressionJob'

const startCompressionMock = vi.fn()
const resetMock = vi.fn()
const retryMock = vi.fn()
const showErrorMock = vi.fn()

let mockCompressionState: CompressionJobState = { status: 'idle' }

vi.mock('../../src/hooks/useCompressionJob', () => ({
  useCompressionJob: () => ({
    compressionState: mockCompressionState,
    startCompression: startCompressionMock,
    reset: resetMock,
    retry: retryMock,
  }),
}))

vi.mock('../../src/hooks/useToast', () => ({
  useToast: () => ({
    showError: showErrorMock,
    showSuccess: vi.fn(),
  }),
}))

const sampleVideo: VideoResponse = {
  id: 'vid-convert-1',
  fileName: 'clip.mp4',
  contentType: 'video/mp4',
  sizeBytes: 12 * 1024 * 1024,
  durationSeconds: 30,
  resolution: { width: 1920, height: 1080 },
  codec: 'h264',
  status: 'Ready',
  createdAt: '2026-12-03T10:00:00Z',
}

describe('ConvertPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    mockCompressionState = { status: 'idle' }
  })

  it('renders all 5 target formats and defaults to WebM when source is MP4', () => {
    render(<ConvertPanel video={sampleVideo} />)

    expect(screen.getByTestId('convert-format-mp4')).toBeInTheDocument()
    expect(screen.getByTestId('convert-format-webm')).toHaveAttribute('aria-checked', 'true')
    expect(screen.getByTestId('convert-format-mov')).toBeInTheDocument()
    expect(screen.getByTestId('convert-format-mkv')).toBeInTheDocument()
    expect(screen.getByTestId('convert-format-avi')).toBeInTheDocument()
  })

  it('defaults to MP4 when source is not MP4', () => {
    render(<ConvertPanel video={{ ...sampleVideo, fileName: 'clip.mkv' }} />)

    expect(screen.getByTestId('convert-format-mp4')).toHaveAttribute('aria-checked', 'true')
  })

  it('submits expected compression request for selected format and quality mode', () => {
    render(<ConvertPanel video={sampleVideo} />)

    fireEvent.click(screen.getByTestId('convert-format-avi'))
    fireEvent.click(screen.getByTestId('convert-quality-high'))
    fireEvent.click(screen.getByTestId('convert-submit-btn'))

    expect(startCompressionMock).toHaveBeenCalledWith({
      format: 'Avi',
      videoCodec: 'H264',
      crf: 18,
      targetWidth: null,
      targetHeight: null,
      audioBitrateKbps: 128,
      targetSizeBytes: null,
      preset: 'Slow',
    })
  })

  it('renders progress state and notifies parent while converting', () => {
    const onConvertingChange = vi.fn()
    mockCompressionState = {
      status: 'polling',
      job: {
        jobId: 'job-1',
        format: 'Mov',
        videoCodec: 'H264',
        crf: 23,
        targetWidth: null,
        targetHeight: null,
        audioBitrateKbps: 128,
        preset: 'Medium',
        status: 'Processing',
        progressPercent: 64,
        error: null,
        outputFileName: null,
        outputDurationSeconds: null,
        outputSizeBytes: null,
      },
    }

    render(<ConvertPanel video={sampleVideo} onConvertingChange={onConvertingChange} />)

    expect(screen.getByTestId('convert-progress-view')).toBeInTheDocument()
    expect(screen.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '64')
    expect(onConvertingChange).toHaveBeenCalledWith(true)
  })

  it('renders download link and reset button when conversion is ready', () => {
    mockCompressionState = {
      status: 'ready',
      job: {
        jobId: 'job-ready-1',
        format: 'Mkv',
        videoCodec: 'H264',
        crf: 23,
        targetWidth: null,
        targetHeight: null,
        audioBitrateKbps: 128,
        preset: 'Medium',
        status: 'Ready',
        progressPercent: 100,
        error: null,
        outputFileName: 'clip_compressed.mkv',
        outputDurationSeconds: 30,
        outputSizeBytes: 5 * 1024 * 1024,
      },
    }

    render(<ConvertPanel video={sampleVideo} />)

    expect(screen.getByTestId('convert-output-filename')).toHaveTextContent('clip_converted.mkv')
    expect(screen.getByTestId('convert-download-link')).toHaveAttribute('download', 'clip_converted.mkv')
    expect(screen.getByTestId('convert-download-link')).toHaveAttribute(
      'href',
      expect.stringContaining('/api/compression-jobs/job-ready-1/download')
    )

    fireEvent.click(screen.getByTestId('convert-another-btn'))
    expect(resetMock).toHaveBeenCalledTimes(1)
  })

  it('renders error state with retry and reset actions', () => {
    mockCompressionState = {
      status: 'failed',
      job: {
        jobId: 'job-failed-1',
        format: 'Avi',
        videoCodec: 'H264',
        crf: 23,
        targetWidth: null,
        targetHeight: null,
        audioBitrateKbps: 128,
        preset: 'Medium',
        status: 'Failed',
        progressPercent: null,
        error: 'Conversion failed',
        outputFileName: null,
        outputDurationSeconds: null,
        outputSizeBytes: null,
      },
      error: 'Conversion failed',
      code: 'MEDIA_PROCESSING_FAILED',
    }

    render(<ConvertPanel video={sampleVideo} />)

    expect(screen.getByRole('alert')).toHaveTextContent('Conversion failed')
    expect(showErrorMock).toHaveBeenCalledWith({
      error: 'Conversion failed',
      code: 'MEDIA_PROCESSING_FAILED',
    })

    fireEvent.click(screen.getByTestId('convert-retry-btn'))
    expect(retryMock).toHaveBeenCalledTimes(1)

    fireEvent.click(screen.getByTestId('convert-reset-btn'))
    expect(resetMock).toHaveBeenCalledTimes(1)
  })
})
