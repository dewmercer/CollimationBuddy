// Packages/CollimationKit/Sources/CollimationUI/SpokenGuidance.swift
//
// Purpose:
//   Speaks the guidance aloud, and confirms a screw turn when the user says "done".
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

@preconcurrency import AVFoundation
import CollimationCore
import SwiftUI

extension View {
    /// Says the screw instructions aloud on this device when Speak Instructions is on, and
    /// confirms calibration turns on a spoken "done" when Say "Done" is on.
    /// - Parameter surface: The session.
    /// - Returns: The view with the behavior added.
    func speaksGuidance<S: ControlSurface>(of surface: S) -> some View {
        modifier(SpokenGuidance(surface: surface))
    }
}

/// A preference of each device (like Zoomed Star): the user turns it on where they can hear it.
enum SpeechSettings {
    /// The setting for speaking instructions.
    static let key = "speakInstructions"
}

private struct SpokenGuidance<S: ControlSurface>: ViewModifier {
    let surface: S
    @AppStorage(SpeechSettings.key) private var enabled = false
    @AppStorage(VoiceCommandSettings.key) private var listens = false
    @State private var voice = GuidanceVoice()

    /// Follows the guidance and the settings.
    /// - Parameter content: The view.
    /// - Returns: The view with the behavior added.
    func body(content: Content) -> some View {
        content
            .onChange(of: surface.guidance) { _, _ in tick() }
            .onChange(of: surface.guidance.calibrationPhase, initial: true) { _, _ in listen() }
            .onChange(of: listens, initial: true) { _, _ in
                voice.confirmsByVoice = listens
                listen()
            }
            .onChange(of: enabled) { _, on in
                if on {
                    voice.confirmOn()
                } else {
                    voice.stop()
                }
            }
            // Between guidance changes: an instruction becomes due once it has held for a while.
            .task(id: enabled) {
                guard enabled else { return }
                while !Task.isCancelled {
                    tick()
                    try? await Task.sleep(for: .milliseconds(500))
                }
            }
            .onDisappear {
                voice.stop()
                voice.stopListening()
            }
    }

    /// Starts or stops listening to fit the settings and the calibration step.
    private func listen() {
        voice.listen(phase: listens ? surface.guidance.calibrationPhase : nil) { [surface] in
            surface.confirmScrewTurned()
        }
    }

    /// Speaks what has to be said now, if anything.
    private func tick() {
        guard enabled else { return }
        voice.update(surface.guidance, starMissing: surface.latestResult.map { $0.quality.contains(.noStar) })
    }
}

/// Feeds guidance to the announcer and speaks what it returns.
@MainActor
private final class GuidanceVoice {
    private var announcer = GuidanceAnnouncer()
    private var speaker: GuidanceSpeaker?
    /// Silent until then, so the confirmation is not cut short.
    private var quietUntil = 0.0
    private var gate = VoiceCommandGate()
    private var listener: DoneListener?
    private var confirm: () -> Void = {}

    private var now: Double { ProcessInfo.processInfo.systemUptime }

    var confirmsByVoice: Bool {
        get { announcer.confirmsByVoice }
        set { announcer.confirmsByVoice = newValue }
    }

    /// Listens for "done" while `phase` waits for a screw turn (nil: not listening).
    /// - Parameters:
    ///   - phase: The calibration step, or nil.
    ///   - confirm: Called when the user says the screw is turned.
    func listen(phase: CalibrationPhase?, confirm: @escaping () -> Void) {
        self.confirm = confirm
        gate.update(phase: phase, time: now)
        if gate.isListening {
            if listener == nil {
                let l = DoneListener()
                l.onRestart = { [weak self] in self?.gate.transcriptRestarted() }
                l.onTranscript = { [weak self] in self?.heard($0) }
                listener = l
            }
            listener?.start()
        } else {
            listener?.stop()
        }
    }

    /// Stops listening.
    func stopListening() {
        listener?.stop()
    }

    /// Handles what was heard: "done" confirms the turn.
    /// - Parameter transcript: Everything recognized so far.
    private func heard(_ transcript: String) {
        guard gate.heard(transcript, time: now, speakingUntil: speaker?.speakingUntil ?? -.infinity) else { return }
        listener?.stop()
        speak("OK.")
        confirm()
    }

    /// Speaks what has changed in the guidance, if anything.
    /// - Parameters:
    ///   - guidance: The guidance now.
    ///   - starMissing: Whether the latest frame has no star; nil without frames.
    func update(_ guidance: GuidanceState, starMissing: Bool?) {
        guard now >= quietUntil, let text = announcer.update(guidance, starMissing: starMissing, time: now) else { return }
        speak(text)
    }

    /// Speech was just turned on: say so (and let the user hear the volume), then start afresh.
    func confirmOn() {
        announcer = GuidanceAnnouncer()
        speak("Spoken instructions are on.")
        quietUntil = now + 1.8
    }

    /// Stops speaking.
    func stop() {
        speaker?.stop()
    }

    /// Speaks a phrase.
    /// - Parameter text: The phrase.
    private func speak(_ text: String) {
        if speaker == nil { speaker = GuidanceSpeaker() } // only once speech is used
        speaker?.speak(text)
    }
}

/// Speaks with the system voice. A newer phrase cuts the current one short at a word boundary,
/// since the latest guidance is what matters. On iOS speech plays even when the phone is set
/// to silent (the user turned it on), lowering other audio meanwhile.
@MainActor
final class GuidanceSpeaker: NSObject, AVSpeechSynthesizerDelegate {
    private let synthesizer = AVSpeechSynthesizer()
    private let voice = GuidanceSpeaker.preferredVoice()
    /// Utterances queued or speaking; the audio session is released when none are left.
    private var pending = 0
    private var lastEnded = -Double.infinity

    /// `.infinity` while speaking, otherwise when the last utterance ended (system uptime).
    var speakingUntil: Double { pending > 0 || synthesizer.isSpeaking ? .infinity : lastEnded }

    /// A speaker that is silent.
    override init() {
        super.init()
        synthesizer.delegate = self
    }

    /// Speaks a phrase, breaking off the one before.
    /// - Parameter text: The phrase.
    func speak(_ text: String) {
        if synthesizer.isSpeaking { synthesizer.stopSpeaking(at: .word) }
        setAudioActive(true)
        let utterance = AVSpeechUtterance(attributedString: Self.pronounced(text))
        utterance.voice = voice
        pending += 1
        synthesizer.speak(utterance)
    }

    /// Stops speaking at once.
    func stop() {
        synthesizer.stopSpeaking(at: .immediate)
    }

    /// A phrase was spoken to its end.
    /// - Parameters:
    ///   - synthesizer: The speech synthesizer.
    ///   - utterance: The phrase.
    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didFinish utterance: AVSpeechUtterance) {
        Task { @MainActor in self.utteranceEnded() }
    }

    /// A phrase was broken off.
    /// - Parameters:
    ///   - synthesizer: The speech synthesizer.
    ///   - utterance: The phrase.
    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didCancel utterance: AVSpeechUtterance) {
        Task { @MainActor in self.utteranceEnded() }
    }

    /// Counts a phrase as done, and releases the audio after the last one.
    private func utteranceEnded() {
        pending = max(0, pending - 1)
        lastEnded = ProcessInfo.processInfo.systemUptime
        if pending == 0 { setAudioActive(false) }
    }

    /// Takes or releases the device's audio for speaking.
    /// - Parameter active: Whether the app is speaking.
    private func setAudioActive(_ active: Bool) {
        VoiceAudio.speaking = active
    }

    /// The phrases are English. Uses an enhanced or premium voice when one is installed.
    /// - Returns: The voice, or nil when the device has none.
    static func preferredVoice() -> AVSpeechSynthesisVoice? {
        let current = AVSpeechSynthesisVoice.currentLanguageCode()
        let language = current.hasPrefix("en") ? current : "en-US"
        let better = AVSpeechSynthesisVoice.speechVoices()
            .filter {
                $0.language == language && $0.quality != .default
                    && !$0.voiceTraits.contains(.isNoveltyVoice) && !$0.voiceTraits.contains(.isPersonalVoice)
            }
            .max { $0.quality.rawValue < $1.quality.rawValue }
        return better ?? AVSpeechSynthesisVoice(language: language)
    }

    /// Screw letters are said as letters: on its own, "A" can come out as the article "uh".
    /// - Parameter text: The phrase.
    /// - Returns: The phrase with its pronunciation.
    static func pronounced(_ text: String) -> NSAttributedString {
        let result = NSMutableAttributedString(string: text)
        let ns = text as NSString
        let ipa = ["A": "ˈeɪ", "B": "ˈbiː", "C": "ˈsiː"]
        let letters = try! NSRegularExpression(pattern: "\\b[ABC]\\b")
        for match in letters.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
            guard let sound = ipa[ns.substring(with: match.range)] else { continue }
            result.addAttribute(NSAttributedString.Key(AVSpeechSynthesisIPANotationAttribute), value: sound, range: match.range)
        }
        return result
    }
}
