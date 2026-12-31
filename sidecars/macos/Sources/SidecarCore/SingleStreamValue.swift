import Foundation

/// Reads the one value ffprobe printed for a single selected stream.
///
/// FFmpeg 7 and 8 print a transport stream's (`.ts`, `.m2ts`) picture stream once for every
/// programme that holds it and once more for itself, with blank lines between. Every line is the
/// same value, so lines that disagree are no answer at all.
enum SingleStreamValue {
    static func read(_ probeOutput: String) -> String? {
        let values = Set(probeOutput.split(whereSeparator: \.isNewline)
            .map { $0.trimmingCharacters(in: .whitespaces).trimmingCharacters(in: CharacterSet(charactersIn: ",")) }
            .filter { !$0.isEmpty })
        return values.count == 1 ? values.first : nil
    }
}
