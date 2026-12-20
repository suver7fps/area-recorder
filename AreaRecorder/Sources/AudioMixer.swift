import AVFoundation

/// Rewrites an MP4 so that all its audio tracks become one AAC track.
/// Video is copied as is (no re-encoding), so this is fast.
enum AudioMixer {
    enum MixError: LocalizedError {
        case failed(String)
        var errorDescription: String? {
            if case .failed(let s) = self { return "Не удалось свести звук: \(s)" }
            return nil
        }
    }

    static func mix(input: URL, output: URL) async throws {
        let asset = AVURLAsset(url: input)
        let videoTracks = try await asset.loadTracks(withMediaType: .video)
        let audioTracks = try await asset.loadTracks(withMediaType: .audio)
        guard audioTracks.count > 1, let video = videoTracks.first else {
            try FileManager.default.moveItem(at: input, to: output)
            return
        }

        let reader = try AVAssetReader(asset: asset)
        let videoOut = AVAssetReaderTrackOutput(track: video, outputSettings: nil)
        videoOut.alwaysCopiesSampleData = false
        let audioOut = AVAssetReaderAudioMixOutput(audioTracks: audioTracks, audioSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVSampleRateKey: 48_000,
            AVNumberOfChannelsKey: 2,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsNonInterleaved: false,
            AVLinearPCMIsBigEndianKey: false,
        ])
        audioOut.alwaysCopiesSampleData = false
        guard reader.canAdd(videoOut), reader.canAdd(audioOut) else { throw MixError.failed("reader") }
        reader.add(videoOut)
        reader.add(audioOut)

        let writer = try AVAssetWriter(outputURL: output, fileType: .mp4)
        let hint = try await video.load(.formatDescriptions).first
        let videoIn = AVAssetWriterInput(mediaType: .video, outputSettings: nil, sourceFormatHint: hint)
        videoIn.transform = try await video.load(.preferredTransform)
        videoIn.expectsMediaDataInRealTime = false
        let audioIn = AVAssetWriterInput(mediaType: .audio, outputSettings: [
            AVFormatIDKey: kAudioFormatMPEG4AAC,
            AVSampleRateKey: 48_000,
            AVNumberOfChannelsKey: 2,
            AVEncoderBitRateKey: 192_000,
        ])
        audioIn.expectsMediaDataInRealTime = false
        guard writer.canAdd(videoIn), writer.canAdd(audioIn) else { throw MixError.failed("writer") }
        writer.add(videoIn)
        writer.add(audioIn)

        guard reader.startReading() else { throw reader.error ?? MixError.failed("startReading") }
        guard writer.startWriting() else { throw writer.error ?? MixError.failed("startWriting") }
        writer.startSession(atSourceTime: .zero)

        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, Error>) in
            let group = DispatchGroup()
            pump(videoOut, into: videoIn, queue: DispatchQueue(label: "mix.video"), group: group)
            pump(audioOut, into: audioIn, queue: DispatchQueue(label: "mix.audio"), group: group)
            group.notify(queue: .global()) {
                if reader.status == .failed {
                    writer.cancelWriting()
                    cont.resume(throwing: reader.error ?? MixError.failed("read"))
                    return
                }
                writer.finishWriting {
                    if writer.status == .completed {
                        cont.resume()
                    } else {
                        cont.resume(throwing: writer.error ?? MixError.failed("write"))
                    }
                }
            }
        }
    }

    private static func pump(_ out: AVAssetReaderOutput, into input: AVAssetWriterInput,
                             queue: DispatchQueue, group: DispatchGroup) {
        group.enter()
        var done = false
        input.requestMediaDataWhenReady(on: queue) {
            guard !done else { return }
            while input.isReadyForMoreMediaData {
                guard let buffer = out.copyNextSampleBuffer(), input.append(buffer) else {
                    done = true
                    input.markAsFinished()
                    group.leave()
                    return
                }
            }
        }
    }
}
