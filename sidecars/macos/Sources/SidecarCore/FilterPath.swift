import Foundation

/// Escapes a POSIX filesystem path for use as an unquoted FFmpeg filter option value
/// (such as `libvmaf=...:log_path=...`).
///
/// Mirrors `Optimisarr.Core.Verification.FfmpegFilterOptionPath.Escape` on POSIX.
/// FFmpeg parses `-lavfi` option values through `av_get_token` twice (first in the
/// filtergraph parser, then in the filter option parser):
/// - `\` becomes `\\\\` so a literal backslash in a filename survives both passes
/// - `'` becomes `\\\'` (pass 1 turns `\\` into `\` and `\'` into `'`, yielding `\'`;
///   pass 2 turns `\'` into a literal `'`; two backslashes fail because pass 1 consumes `'`)
/// - `:` becomes `\\:` (pass 1 leaves `\:`; pass 2 leaves literal `:`)
/// - `,`, `;`, `[`, `]` become `\,`, `\;`, `\[`, `\]` for pass 1
/// - leading/trailing spaces, tabs and line breaks become `\\\` + character so neither pass trims it
/// - interior spaces pass through verbatim
///
/// `LiveFilterPathTests` proves the rule against the bundled FFmpeg.
public enum FilterPath {
    public static func forFilterOption(_ path: String) -> String {
        let scalars = Array(path.unicodeScalars)
        // Exactly what av_get_token trims. Other Unicode spaces are ordinary characters to FFmpeg.
        let isTrimmed = { (scalar: Unicode.Scalar) in " \t\n\r".unicodeScalars.contains(scalar) }
        let leadingEnd = scalars.prefix(while: isTrimmed).count
        let trailingStart = scalars.count - scalars.reversed().prefix(while: isTrimmed).count

        var result = String()
        result.reserveCapacity(path.utf8.count + 8)
        for (index, scalar) in scalars.enumerated() {
            if index < leadingEnd || index >= trailingStart {
                result.append("\\\\\\")
                result.unicodeScalars.append(scalar)
                continue
            }

            switch scalar {
            case "\\":
                result.append("\\\\\\\\")
            case "'":
                result.append("\\\\\\'")
            case ":":
                result.append("\\\\:")
            case ",", ";", "[", "]":
                result.append("\\")
                result.unicodeScalars.append(scalar)
            default:
                result.unicodeScalars.append(scalar)
            }
        }
        return result
    }
}
