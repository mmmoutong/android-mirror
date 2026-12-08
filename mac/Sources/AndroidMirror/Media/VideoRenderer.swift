import AVFoundation
import CoreMedia
import Foundation

/// 把 scrcpy 的 Annex-B 码流封装成 CMSampleBuffer，交给 AVSampleBufferDisplayLayer 硬解显示。
final class VideoRenderer {
    let layer = AVSampleBufferDisplayLayer()
    private let codec: VideoCodec
    private var format: CMVideoFormatDescription?
    private var parameterSets: [Data] = []
    /// 解码出错时请求手机重新发关键帧
    var onNeedKeyFrame: (() -> Void)?
    private var waitingForKeyFrame = true

    init(codec: VideoCodec) {
        self.codec = codec
        layer.videoGravity = .resizeAspect
        layer.backgroundColor = CGColor(gray: 0, alpha: 1)
    }

    private var renderer: AVSampleBufferVideoRenderer { layer.sampleBufferRenderer }

    /// 在视频线程上调用。
    func handle(_ data: Data, isConfig: Bool, isKeyFrame: Bool) {
        var nalus = Self.splitAnnexB(data)

        // 参数集（SPS/PPS/VPS）可能单独作为 config 包到达，也可能夹在关键帧里
        let params = nalus.filter { isParameterSet($0) }
        if !params.isEmpty {
            updateFormat(params)
            nalus.removeAll { isParameterSet($0) }
        }
        if isConfig || nalus.isEmpty { return }

        if waitingForKeyFrame {
            guard isKeyFrame else { return }
            waitingForKeyFrame = false
        }

        if renderer.status == .failed || renderer.requiresFlushToResumeDecoding {
            renderer.flush()
            waitingForKeyFrame = true
            onNeedKeyFrame?()
            return
        }

        guard let format, let sample = makeSampleBuffer(nalus, format: format) else { return }
        renderer.enqueue(sample)
    }

    func flush() {
        renderer.flush(removingDisplayedImage: false, completionHandler: nil)
        waitingForKeyFrame = true
    }

    // MARK: - 码流处理

    private func nalType(_ nalu: Data) -> UInt8 {
        let b = nalu[nalu.startIndex]
        switch codec {
        case .h264: return b & 0x1F
        case .h265: return (b >> 1) & 0x3F
        case .av1: return 0
        }
    }

    private func isParameterSet(_ nalu: Data) -> Bool {
        guard !nalu.isEmpty else { return false }
        let t = nalType(nalu)
        switch codec {
        case .h264: return t == 7 || t == 8           // SPS, PPS
        case .h265: return t == 32 || t == 33 || t == 34 // VPS, SPS, PPS
        case .av1: return false
        }
    }

    private func updateFormat(_ params: [Data]) {
        guard params != parameterSets else { return }
        var newFormat: CMVideoFormatDescription?
        let status: OSStatus = Self.withPointers(params) { ptrs, sizes in
            switch codec {
            case .h264:
                return CMVideoFormatDescriptionCreateFromH264ParameterSets(
                    allocator: kCFAllocatorDefault, parameterSetCount: params.count,
                    parameterSetPointers: ptrs, parameterSetSizes: sizes,
                    nalUnitHeaderLength: 4, formatDescriptionOut: &newFormat)
            case .h265:
                return CMVideoFormatDescriptionCreateFromHEVCParameterSets(
                    allocator: kCFAllocatorDefault, parameterSetCount: params.count,
                    parameterSetPointers: ptrs, parameterSetSizes: sizes,
                    nalUnitHeaderLength: 4, extensions: nil, formatDescriptionOut: &newFormat)
            case .av1:
                return -1
            }
        }
        if status == noErr, let newFormat {
            parameterSets = params
            format = newFormat
            waitingForKeyFrame = true
            NSLog("[video] 新格式 \(CMVideoFormatDescriptionGetDimensions(newFormat))")
        } else {
            NSLog("[video] 创建格式描述失败：\(status)")
        }
    }

    private func makeSampleBuffer(_ nalus: [Data], format: CMVideoFormatDescription) -> CMSampleBuffer? {
        // Annex-B → AVCC/HVCC：每个 NALU 前加 4 字节大端长度
        var avcc = Data(capacity: nalus.reduce(0) { $0 + $1.count + 4 })
        for n in nalus {
            avcc.appendBE(UInt32(n.count))
            avcc.append(n)
        }

        var block: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault, memoryBlock: nil, blockLength: avcc.count,
            blockAllocator: kCFAllocatorDefault, customBlockSource: nil, offsetToData: 0,
            dataLength: avcc.count, flags: 0, blockBufferOut: &block) == noErr, let block else { return nil }
        let copied = avcc.withUnsafeBytes {
            CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: block,
                                          offsetIntoDestination: 0, dataLength: avcc.count)
        }
        guard copied == noErr else { return nil }

        var sample: CMSampleBuffer?
        var size = avcc.count
        guard CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault, dataBuffer: block, formatDescription: format,
            sampleCount: 1, sampleTimingEntryCount: 0, sampleTimingArray: nil,
            sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &sample) == noErr,
            let sample else { return nil }

        // 不做缓冲，收到即显示（最低延迟）
        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true),
           CFArrayGetCount(attachments) > 0 {
            let dict = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
            CFDictionarySetValue(dict,
                                 Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
                                 Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
        }
        return sample
    }

    /// 按起始码（00 00 01 / 00 00 00 01）切分 NALU。
    static func splitAnnexB(_ data: Data) -> [Data] {
        var result: [Data] = []
        let bytes = [UInt8](data)
        let n = bytes.count
        var i = 0
        var start = -1
        while i + 2 < n {
            if bytes[i] == 0 && bytes[i + 1] == 0 && bytes[i + 2] == 1 {
                if start >= 0 {
                    var end = i
                    if end > start && bytes[end - 1] == 0 { end -= 1 } // 4 字节起始码的前导 0
                    if end > start { result.append(Data(bytes[start..<end])) }
                }
                i += 3
                start = i
            } else {
                i += 1
            }
        }
        if start >= 0 && start < n {
            result.append(Data(bytes[start..<n]))
        } else if start < 0 && n > 0 {
            result.append(data) // 没有起始码：当作单个 NALU
        }
        return result
    }

    private static func withPointers(_ datas: [Data],
                                     _ body: (UnsafePointer<UnsafePointer<UInt8>>, UnsafePointer<Int>) -> OSStatus) -> OSStatus {
        let buffers = datas.map { d -> UnsafeMutablePointer<UInt8> in
            let p = UnsafeMutablePointer<UInt8>.allocate(capacity: d.count)
            d.copyBytes(to: p, count: d.count)
            return p
        }
        defer { buffers.forEach { $0.deallocate() } }
        let ptrs = buffers.map { UnsafePointer($0) }
        let sizes = datas.map { $0.count }
        return ptrs.withUnsafeBufferPointer { p in
            sizes.withUnsafeBufferPointer { s in body(p.baseAddress!, s.baseAddress!) }
        }
    }
}
