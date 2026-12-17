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

    /// Adds bytes from the stream and returns every message they complete.
    /// - Parameter chunk: The next bytes, of any length.
    /// - Returns: The completed messages, in order; leftover bytes wait for the next chunk.
    /// - Throws: `WireError` when a length is out of range or a message is malformed.
    public mutating func append(_ chunk: Data) throws -> [WireMessage] {
        buffer.append(chunk)
        var messages: [WireMessage] = []
        // Reads advance an offset; the buffer is compacted once at the end. Copying the rest
        // after every message would cost quadratic time for a chunk of many tiny messages.
        var offset = buffer.startIndex
        defer { buffer = offset == buffer.startIndex ? buffer : Data(buffer[offset...]) }
        while buffer.endIndex - offset >= 4 {
            let length = Int(buffer.readUInt32(at: offset - buffer.startIndex))
            guard length >= 1, length <= WireCodec.maxMessageSize else { throw WireError.tooLarge(length) }
            guard buffer.endIndex - offset >= 4 + length else { break }
            let kind = buffer[offset + 4]
            let payload = buffer.subdata(in: (offset + 5)..<(offset + 4 + length))
            offset += 4 + length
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
