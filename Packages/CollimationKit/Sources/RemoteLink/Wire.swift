import Foundation

/// Wire format: `[UInt32 BE length][UInt8 kind][payload]`, where `length` counts kind + payload.
///
/// - kind 0: JSON (`HostMessage` or `RemoteCommand`)
/// - kind 1: frame — `[UInt32 BE header length][FrameHeader JSON][JPEG bytes]`
/// - kind 2: sealed — one whole encoded message of kind 0 or 1, encrypted (see `LinkSecurity`)
public enum WireMessage: Sendable, Equatable {
    case json(Data)
    case frame(header: Data, image: Data)
    /// Ciphertext followed by the 16-byte tag.
    case sealed(Data)

    var isSealed: Bool {
        if case .sealed = self { true } else { false }
    }
}

public enum WireError: Error, Equatable {
    case tooLarge(Int)
    case unknownKind(UInt8)
    case malformedFrame
}

public enum WireCodec {
    public static let maxMessageSize = 8 * 1024 * 1024

    public static func encode(_ message: WireMessage) -> Data {
        var payload = Data()
        switch message {
        case .json(let d):
            payload.append(0)
            payload.append(d)
        case .frame(let header, let image):
            payload.append(1)
            payload.append(bigEndian: UInt32(header.count))
            payload.append(header)
            payload.append(image)
        case .sealed(let d):
            payload.append(2)
            payload.append(d)
        }
        var out = Data(capacity: payload.count + 4)
        out.append(bigEndian: UInt32(payload.count))
        out.append(payload)
        return out
    }

    public static func encodeJSON<T: Encodable>(_ value: T) throws -> Data {
        encode(.json(try JSONEncoder().encode(value)))
    }
}

/// Reassembles messages from a TCP byte stream, which may split or merge them arbitrarily.
public struct WireReader: Sendable {
    private var buffer = Data()

    public init() {}

    public mutating func append(_ chunk: Data) throws -> [WireMessage] {
        buffer.append(chunk)
        var messages: [WireMessage] = []
        while buffer.count >= 4 {
            let length = Int(buffer.readUInt32(at: 0))
            guard length >= 1, length <= WireCodec.maxMessageSize else { throw WireError.tooLarge(length) }
            guard buffer.count >= 4 + length else { break }
            let base = buffer.startIndex
            let kind = buffer[base + 4]
            let payload = buffer.subdata(in: (base + 5)..<(base + 4 + length))
            buffer = buffer.subdata(in: (base + 4 + length)..<buffer.endIndex)
            switch kind {
            case 0:
                messages.append(.json(payload))
            case 1:
                guard payload.count >= 4 else { throw WireError.malformedFrame }
                let headerLength = Int(payload.readUInt32(at: 0))
                guard payload.count >= 4 + headerLength else { throw WireError.malformedFrame }
                let p = payload.startIndex
                messages.append(.frame(
                    header: payload.subdata(in: (p + 4)..<(p + 4 + headerLength)),
                    image: payload.subdata(in: (p + 4 + headerLength)..<payload.endIndex)
                ))
            case 2:
                messages.append(.sealed(payload))
            default:
                throw WireError.unknownKind(kind)
            }
        }
        return messages
    }
}

extension Data {
    mutating func append(bigEndian v: UInt32) {
        Swift.withUnsafeBytes(of: v.bigEndian) { append(contentsOf: $0) }
    }

    func readUInt32(at offset: Int) -> UInt32 {
        let i = startIndex + offset
        return UInt32(self[i]) << 24 | UInt32(self[i + 1]) << 16 | UInt32(self[i + 2]) << 8 | UInt32(self[i + 3])
    }
}
