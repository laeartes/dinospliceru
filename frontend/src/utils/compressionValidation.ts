import type {
  CompressionRequest,
  EncodingPresetOption,
  OutputContainerFormat,
  VideoCodecOption,
} from '../api/compressionApi'
import type { Resolution } from '../api/videoApi'

export const MIN_CRF = 0
export const MAX_H264_CRF = 51
export const MAX_VP9_CRF = 63
export const MIN_AUDIO_BITRATE_KBPS = 32
export const MAX_AUDIO_BITRATE_KBPS = 512
export const MIN_TARGET_VIDEO_BITRATE_KBPS = 50
const DEFAULT_AUDIO_BITRATE_KBPS = 128
const CONTAINER_OVERHEAD_FACTOR = 0.90

export type ResolutionPreset = 'original' | '1080p' | '720p' | '480p' | 'custom'

export const RESOLUTION_PRESET_DIMENSIONS: Record<
  Exclude<ResolutionPreset, 'original' | 'custom'>,
  Resolution
> = {
  '1080p': { width: 1920, height: 1080 },
  '720p': { width: 1280, height: 720 },
  '480p': { width: 854, height: 480 },
}

export interface OutputFormatOption {
  value: OutputContainerFormat
  label: string
  codecLabel: string
  defaultCodec: VideoCodecOption
  description: string
}

export const OUTPUT_FORMAT_OPTIONS: ReadonlyArray<OutputFormatOption> = [
  { value: 'Mp4', label: 'MP4', codecLabel: 'H.264 / AAC', defaultCodec: 'H264', description: 'Universal compatibility' },
  { value: 'Webm', label: 'WebM', codecLabel: 'VP9 / Opus', defaultCodec: 'Vp9', description: 'Web-optimized compression' },
  { value: 'Mov', label: 'MOV', codecLabel: 'H.264 / AAC', defaultCodec: 'H264', description: 'Apple / QuickTime' },
  { value: 'Mkv', label: 'MKV', codecLabel: 'H.264 / AAC', defaultCodec: 'H264', description: 'Flexible container' },
  { value: 'Avi', label: 'AVI', codecLabel: 'H.264 / MP3', defaultCodec: 'H264', description: 'Legacy playback' },
]

export function getCompatibleCodec(format: OutputContainerFormat): VideoCodecOption {
  return format === 'Webm' ? 'Vp9' : 'H264'
}

export function isCompatibleFormatCodec(
  format: OutputContainerFormat,
  codec: VideoCodecOption
): boolean {
  if (format === 'Mkv') return codec === 'H264' || codec === 'Vp9'
  if (format === 'Webm') return codec === 'Vp9'
  return codec === 'H264'
}

export function getMaxCrf(codec: VideoCodecOption): number {
  return codec === 'H264' ? MAX_H264_CRF : MAX_VP9_CRF
}

export function getCrfQualityHint(crf: number, codec: VideoCodecOption): string {
  if (crf <= 0) return 'Lossless (huge file)'
  const highCutoff = codec === 'H264' ? 18 : 22
  const balancedCutoff = codec === 'H264' ? 28 : 35
  const smallCutoff = codec === 'H264' ? 38 : 48
  if (crf <= highCutoff) return 'High quality (larger file)'
  if (crf <= balancedCutoff) return 'Balanced quality & size (｡•̀ᴗ-)✧'
  if (crf <= smallCutoff) return 'Smaller file (visible compression)'
  return 'Lowest quality (smallest file)'
}

export interface CompressionFormInput {
  format: OutputContainerFormat
  videoCodec: VideoCodecOption
  crfInput: string
  resolutionPreset: ResolutionPreset
  customWidthInput: string
  customHeightInput: string
  preset: EncodingPresetOption
  audioBitrateKbps: number | null
  targetSizeMbInput?: string
}

export type CompressionValidationResult =
  | { request: CompressionRequest; error: null }
  | { request: null; error: string }

function parseDimension(raw: string): number | null {
  const trimmed = raw.trim()
  if (!/^\d+$/.test(trimmed)) return null
  return Number(trimmed)
}

function validateDimension(name: string, value: number, maxSource: number | undefined): string | null {
  if (value <= 0) return `${name} must be a positive integer (；´Д｀)`
  if (value % 2 !== 0) return `${name} must be an even number (divisible by 2) (；´Д｀)`
  if (maxSource !== undefined && value > maxSource) {
    return `${name} (${value}) cannot exceed source dimension (${maxSource}) (；´Д｀)`
  }
  return null
}

/** Validates compression form inputs against backend codec, CRF, resolution, audio, and target-size rules. */
export function validateCompressionParameters(
  input: CompressionFormInput,
  sourceResolution: Resolution | null,
  sourceDurationSeconds: number | null = null
): CompressionValidationResult {
  if (!isCompatibleFormatCodec(input.format, input.videoCodec)) {
    return {
      request: null,
      error: `Format ${input.format} is not compatible with codec ${input.videoCodec} (；´Д｀)`,
    }
  }

  const trimmedCrf = input.crfInput.trim()
  const maxCrf = getMaxCrf(input.videoCodec)
  if (!/^-?\d+$/.test(trimmedCrf)) {
    return { request: null, error: `CRF must be a whole number between ${MIN_CRF} and ${maxCrf} (；´Д｀)` }
  }

  const crf = Number(trimmedCrf)
  if (crf < MIN_CRF || crf > maxCrf) {
    return {
      request: null,
      error: `CRF must be between ${MIN_CRF} and ${maxCrf} for ${input.videoCodec} (；´Д｀)`,
    }
  }

  let targetWidth: number | null = null
  let targetHeight: number | null = null

  if (input.resolutionPreset === 'custom') {
    const w = parseDimension(input.customWidthInput)
    const h = parseDimension(input.customHeightInput)
    if (w === null || h === null) {
      return { request: null, error: 'Enter both custom width and height as positive even integers (；´Д｀)' }
    }
    const wErr = validateDimension('Width', w, sourceResolution?.width)
    if (wErr) return { request: null, error: wErr }
    const hErr = validateDimension('Height', h, sourceResolution?.height)
    if (hErr) return { request: null, error: hErr }
    targetWidth = w
    targetHeight = h
  } else if (input.resolutionPreset !== 'original') {
    const dims = RESOLUTION_PRESET_DIMENSIONS[input.resolutionPreset]
    const wErr = validateDimension('Width', dims.width, sourceResolution?.width)
    if (wErr) return { request: null, error: wErr }
    const hErr = validateDimension('Height', dims.height, sourceResolution?.height)
    if (hErr) return { request: null, error: hErr }
    targetWidth = dims.width
    targetHeight = dims.height
  }

  if (
    input.audioBitrateKbps !== null &&
    (input.audioBitrateKbps < MIN_AUDIO_BITRATE_KBPS || input.audioBitrateKbps > MAX_AUDIO_BITRATE_KBPS)
  ) {
    return {
      request: null,
      error: `Audio bitrate must be between ${MIN_AUDIO_BITRATE_KBPS} and ${MAX_AUDIO_BITRATE_KBPS} kbps (；´Д｀)`,
    }
  }

  let targetSizeBytes: number | null = null
  const trimmedTargetMb = input.targetSizeMbInput?.trim() ?? ''
  if (trimmedTargetMb !== '') {
    if (!/^\d+(\.\d+)?$/.test(trimmedTargetMb) || Number(trimmedTargetMb) <= 0) {
      return {
        request: null,
        error: 'Target size must be a positive number in MB (；´Д｀)',
      }
    }

    targetSizeBytes = Math.round(Number(trimmedTargetMb) * 1024 * 1024)
    if (sourceDurationSeconds !== null && sourceDurationSeconds > 0) {
      const totalKbps = ((targetSizeBytes * 8) / sourceDurationSeconds / 1000) * CONTAINER_OVERHEAD_FACTOR
      const audioKbps = input.audioBitrateKbps ?? DEFAULT_AUDIO_BITRATE_KBPS
      const videoBitrateKbps = Math.floor(totalKbps - audioKbps)
      if (videoBitrateKbps < MIN_TARGET_VIDEO_BITRATE_KBPS) {
        return {
          request: null,
          error: "Target size is too small for this video's duration and audio bitrate (；´Д｀)",
        }
      }
    }
  }

  return {
    request: {
      format: input.format,
      videoCodec: input.videoCodec,
      crf,
      targetWidth,
      targetHeight,
      audioBitrateKbps: input.audioBitrateKbps,
      targetSizeBytes,
      preset: input.preset,
    },
    error: null,
  }
}

/** Computes bytes and percentage saved compared to the original file size. */
export function calculateSizeSavings(
  originalBytes: number,
  compressedBytes: number
): { savedBytes: number; percentSaved: number } {
  if (originalBytes <= 0) return { savedBytes: 0, percentSaved: 0 }
  const savedBytes = originalBytes - compressedBytes
  const percentSaved = Math.round((savedBytes / originalBytes) * 1000) / 10
  return { savedBytes, percentSaved }
}
