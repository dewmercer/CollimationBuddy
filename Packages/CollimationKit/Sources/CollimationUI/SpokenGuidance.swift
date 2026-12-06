@preconcurrency import AVFoundation
import CollimationCore
import SwiftUI

extension View {
    /// Says the screw instructions aloud on this device when Speak Instructions is on.
    func speaksGuidance<S: ControlSurface>(of surface: S) -> some View {
        modifier(SpokenGuidance(surface: surface))
    }
}

/// A preference of each device (like Zoomed Star): the user turns it on where they can hear it.
enum SpeechSettings {
    static let key = "speakInstructions"
}

private struct SpokenGuidance<S: ControlSurface>: ViewModifier {
    let surface: S
    @AppStorage(SpeechSettings.key) private var enabled = false
    @State private var voice = GuidanceVoice()

    func body(content: Content) -> some View {
        content
            .onChange(of: surface.guidance) { _, _ in tick() }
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
            .onDisappear { voice.stop() }
    }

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

    private var now: Double { ProcessInfo.processInfo.systemUptime }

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

    func stop() {
        speaker?.stop()
    }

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

    override init() {
        super.init()
        synthesizer.delegate = self
    }

    func speak(_ text: String) {
        if synthesizer.isSpeaking { synthesizer.stopSpeaking(at: .word) }
        setAudioActive(true)
        let utterance = AVSpeechUtterance(attributedString: Self.pronounced(text))
        utterance.voice = voice
        pending += 1
        synthesizer.speak(utterance)
    }

    func stop() {
        synthesizer.stopSpeaking(at: .immediate)
    }

    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didFinish utterance: AVSpeechUtterance) {
        Task { @MainActor in self.utteranceEnded() }
    }

    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didCancel utterance: AVSpeechUtterance) {
        Task { @MainActor in self.utteranceEnded() }
    }

    private func utteranceEnded() {
        pending = max(0, pending - 1)
        if pending == 0 { setAudioActive(false) }
    }

    private func setAudioActive(_ active: Bool) {
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        if active {
            try? session.setCategory(.playback, mode: .voicePrompt,
                                     options: [.duckOthers, .interruptSpokenAudioAndMixWithOthers])
            try? session.setActive(true)
        } else {
            try? session.setActive(false, options: .notifyOthersOnDeactivation)
        }
        #endif
    }

    /// The phrases are English. Uses an enhanced or premium voice when one is installed.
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
