import Foundation
import Testing
@testable import SidecarCore

@Suite("FFmpeg filter-option path escaping")
struct FilterPathTests {
    @Test("plain POSIX paths pass through unchanged")
    func plainPath() {
        let path = "/Users/example/Library/Application Support/OptimisarrSidecar/work/vmaf.json"
        #expect(FilterPath.forFilterOption(path) == path)
    }

    @Test("apostrophes, colons, delimiters, backslashes, and edge spaces survive both FFmpeg parser passes")
    func escapesSpecialCharacters() {
        #expect(
            FilterPath.forFilterOption("/Volumes/O'Brien/vmaf.json")
                == "/Volumes/O\\\\\\'Brien/vmaf.json"
        )
        #expect(
            FilterPath.forFilterOption("/Volumes/vol:1/score:2.json")
                == "/Volumes/vol\\\\:1/score\\\\:2.json"
        )
        #expect(
            FilterPath.forFilterOption("/work/a,b;c/[1]/vmaf[2].json")
                == "/work/a\\,b\\;c/\\[1\\]/vmaf\\[2\\].json"
        )
        #expect(
            FilterPath.forFilterOption("/work/dir\\sub/file\\name.json")
                == "/work/dir\\\\\\\\sub/file\\\\\\\\name.json"
        )
        #expect(
            FilterPath.forFilterOption(" /work/my dir/vmaf.json ")
                == "\\\\\\ /work/my dir/vmaf.json\\\\\\ "
        )
        #expect(
            FilterPath.forFilterOption("\t/work/file.json\r\n")
                == "\\\\\\\t/work/file.json\\\\\\\r\\\\\\\n"
        )
    }

    @Test("only the whitespace FFmpeg trims is escaped, as on the server")
    func leavesOtherWhitespaceAlone() {
        let path = "\u{200B}\u{A0}/work/file.json\u{A0}\u{200B}"
        #expect(FilterPath.forFilterOption(path) == path)
    }

    @Test("MeasurementCommand escapes only the filter log path and leaves input arguments raw")
    func materialisesMeasurementCommandWithEscapedLogPath() throws {
        let template = [
            "-nostdin", "-v", "error", "-stats",
            "-i", "{{distorted}}", "-i", "{{reference}}",
            "-lavfi", "[0:v][1:v]libvmaf=log_fmt=json:log_path={{log}}:shortest=1:repeatlast=0",
            "-f", "null", "-",
        ]
        let command = try MeasurementCommand.validate(template)
        let dir = "/tmp/O'Brien [vol:1],a;b"
        let distorted = URL(fileURLWithPath: "\(dir)/candidate.mkv")
        let reference = URL(fileURLWithPath: "\(dir)/source.mkv")
        let log = URL(fileURLWithPath: "\(dir)/vmaf.json")

        let materialised = command.materialise(distorted: distorted, reference: reference, log: log)

        #expect(materialised[5] == distorted.path)
        #expect(materialised[7] == reference.path)
        #expect(materialised[9] == "[0:v][1:v]libvmaf=log_fmt=json:log_path=/tmp/O\\\\\\'Brien \\[vol\\\\:1\\]\\,a\\;b/vmaf.json:shortest=1:repeatlast=0")
    }

    @Test("CapabilityProber escapes unusual scratch directory paths in its libvmaf probe graph")
    func capabilityProberEscapesLogPath() async {
        let scratch = FileManager.default.temporaryDirectory
            .appendingPathComponent("optimisarr-probe-O'Brien [vol:1],a;b-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: scratch) }

        let runner = ScriptedRunner([
            "encoders": (0, " V....D libx265              libx265 H.265 / HEVC"),
            "filters": (0, "libvmaf"),
            "libx265": (0, ""),
        ])
        let prober = CapabilityProber(
            ffmpeg: URL(fileURLWithPath: "/fake/ffmpeg"),
            runner: runner,
            scratchDirectory: scratch,
            native: nil
        )

        let capabilities = await prober.probe(name: "Mac")

        #expect(capabilities.vmaf == .cpu)
        #expect(runner.vmafFilterGraphs.count == 2)
        for graph in runner.vmafFilterGraphs {
            #expect(!graph.contains("log_path='"))
            #expect(graph.contains("O\\\\\\'Brien \\[vol\\\\:1\\]\\,a\\;b"))
        }
    }
}
