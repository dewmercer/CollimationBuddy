@preconcurrency import AVFoundation
@preconcurrency import Speech

/// A preference of each device (like Speak Instructions): listen where you can be heard.
enum VoiceCommandSettings {
    static let key = "listenForDone"

    /// Asks for the microphone and speech recognition. True when both are allowed.
    @MainActor static func requestPermission() async -> Bool {
        guard await requestSpeechAuthorization() else { return false }
        return await AVAudioApplication.requestRecordPermission()
    }

    /// Nonisolated: the system calls back on a background queue, and a closure written in a
    /// main-actor context would trap there (Swift 6 checks the executor at run time).
    private nonisolated static func requestSpeechAuthorization() async -> Bool {
        await withCheckedContinuation { (done: CheckedContinuation<Bool, Never>) in
            SFSpeechRecognizer.requestAuthorization { done.resume(returning: $0 == .authorized) }
        }
    }

    static var isPermitted: Bool {
        SFSpeechRecognizer.authorizationStatus() == .authorized
            && AVAudioApplication.shared.recordPermission == .granted
    }
}

/// The one audio session that speaking and listening share (iOS). Listening needs play-and-record,
/// which also plays speech, so it wins while both are wanted.
@MainActor
enum VoiceAudio {
    static var speaking = false { didSet { update() } }
    static var listening = false { didSet { update() } }

    private static func update() {
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        if listening {
            // AirPods' microphone needs the hands-free profile; speech still comes out of them.
            try? session.setCategory(.playAndRecord, mode: .default,
                                     options: [.duckOthers, .defaultToSpeaker, .allowBluetoothHFP])
            try? session.setActive(true)
        } else if speaking {
            try? session.setCategory(.playback, mode: .voicePrompt,
                                     options: [.duckOthers, .interruptSpokenAudioAndMixWithOthers])
            try? session.setActive(true)
        } else {
            try? session.setActive(false, options: .notifyOthersOnDeactivation)
        }
        #endif
    }
}

/// Listens to the microphone with on-device speech recognition and reports the running transcript.
/// Recognition tasks are limited to about a minute, so it starts a fresh one before then (and after
/// an error), for as long as it is wanted.
@MainActor
final class DoneListener {
    /// The transcript so far of the current recognition task.
    var onTranscript: (String) -> Void = { _ in }
    /// A new recognition task started (its transcript starts empty).
    var onRestart: () -> Void = {}

    private let recognizer: SFSpeechRecognizer?
    private var engine: AVAudioEngine?
    private var task: SFSpeechRecognitionTask?
    private var request: SFSpeechAudioBufferRecognitionRequest?
    private var wanted = false
    private var generation = 0
    private var startedAt = 0.0
    private var timer: Task<Void, Never>?

    private static let taskSeconds = 50.0

    init() {
        // The command is English, like the spoken instructions.
        let current = Locale.current
        recognizer = SFSpeechRecognizer(locale: current.language.languageCode == .english ? current : Locale(identifier: "en-US"))
    }

    var isRunning: Bool { engine != nil }

    func start() {
        guard !wanted else { return }
        wanted = true
        begin()
    }

    func stop() {
        wanted = false
        end()
    }

    private func begin() {
        guard wanted, engine == nil, VoiceCommandSettings.isPermitted,
              let recognizer, recognizer.isAvailable else {
            retry(after: 3)
            return
        }
        VoiceAudio.listening = true
        let request = SFSpeechAudioBufferRecognitionRequest()
        request.shouldReportPartialResults = true
        request.contextualStrings = ["Done"]
        request.taskHint = .confirmation
        if recognizer.supportsOnDeviceRecognition { request.requiresOnDeviceRecognition = true }

        let engine = AVAudioEngine()
        let input = engine.inputNode
        let format = input.outputFormat(forBus: 0)
        guard format.sampleRate > 0, format.channelCount > 0 else {
            VoiceAudio.listening = false
            retry(after: 3)
            return
        }
        Self.feed(input, format: format, into: request)
        engine.prepare()
        do {
            try engine.start()
        } catch {
            input.removeTap(onBus: 0)
            VoiceAudio.listening = false
            retry(after: 3)
            return
        }
        self.engine = engine
        self.request = request
        generation += 1
        let gen = generation
        startedAt = ProcessInfo.processInfo.systemUptime
        onRestart()
        task = Self.recognize(request, with: recognizer) { [weak self] text, finished in
            Task { @MainActor in self?.handle(text, finished: finished, generation: gen) }
        }
        timer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(Self.taskSeconds))
            guard !Task.isCancelled else { return }
            self?.restart(generation: gen)
        }
    }

    /// Off the main actor: results arrive on a background queue.
    private nonisolated static func recognize(
        _ request: SFSpeechAudioBufferRecognitionRequest, with recognizer: SFSpeechRecognizer,
        report: @escaping @Sendable (String?, Bool) -> Void
    ) -> SFSpeechRecognitionTask {
        recognizer.recognitionTask(with: request) { result, error in
            report(result?.bestTranscription.formattedString, error != nil || (result?.isFinal ?? false))
        }
    }

    /// Off the main actor: the tap runs on the audio thread.
    private nonisolated static func feed(_ input: AVAudioInputNode, format: AVAudioFormat,
                                         into request: SFSpeechAudioBufferRecognitionRequest) {
        nonisolated(unsafe) let request = request
        input.installTap(onBus: 0, bufferSize: 1024, format: format) { buffer, _ in
            request.append(buffer)
        }
    }

    private func handle(_ text: String?, finished: Bool, generation gen: Int) {
        guard gen == generation else { return }
        if let text { onTranscript(text) }
        if finished { restart(generation: gen) }
    }

    private func restart(generation gen: Int) {
        guard gen == generation else { return }
        // A task that failed at once (e.g. recognition unavailable) shouldn't spin.
        let quick = ProcessInfo.processInfo.systemUptime - startedAt < 2
        end()
        retry(after: quick ? 3 : 0.2)
    }

    private func retry(after seconds: Double) {
        guard wanted else { return }
        timer?.cancel()
        timer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled else { return }
            self?.begin()
        }
    }

    private func end() {
        generation += 1
        timer?.cancel()
        timer = nil
        task?.cancel()
        task = nil
        request?.endAudio()
        request = nil
        if let engine {
            engine.stop()
            engine.inputNode.removeTap(onBus: 0)
        }
        engine = nil
        VoiceAudio.listening = false
    }
}
