import CryptoKit
import Foundation
import OahuSwiftUI
@testable import Sessions
import Testing

// The recorded sessions of tests/conformance/sessions, played through the generated model on a scripted port, as the
// sessions' README says a player checks them.
@MainActor
struct SessionPlaybackTests {
    nonisolated static let files = ["SessionViewModel.lifecycle.json", "SessionViewModel.refused-batch.json"]

    // The hash is the generated code's, and is the first 8 bytes of the SHA-256 of the signature's lines joined by line
    // feeds, as a player whose generated code does not carry it computes it.
    @Test(arguments: files)
    func theHashIsTheGeneratedCodesAndTheSignatures(_ name: String) throws {
        let file = try SessionFile(name)

        let digest = Array(SHA256.hash(data: Data(file.signature.joined(separator: "\n").utf8)))
        #expect(digest.prefix(8).reduce(UInt64(0)) { $0 << 8 | UInt64($1) } == file.hash)
        #expect(SessionViewModelScreenProvider().contractHash == file.hash)
    }

    @Test func theLifecycleSessionPlays() async throws {
        let player = SessionPlayer(try SessionFile("SessionViewModel.lifecycle.json"))

        await player.play()

        #expect(player.problems == [])
        #expect(player.faults == [])
        #expect(player.notices == [.saved(name: "first", size: 1), .saved(name: "second", size: -1)])
        #expect(player.pings == 2)
    }

    // The batch the runtime refuses faults once, through the port, and the list keeps its rows; a fault ends the app, so
    // the session ends there. The connection's stop returns here, as the runtime's own tests let it, instead of stopping
    // the process.
    @Test func theRefusedBatchSessionFaultsAndKeepsTheRows() async throws {
        let file = try SessionFile("SessionViewModel.refused-batch.json")
        let player = SessionPlayer(file)

        await player.play()

        #expect(player.problems == [])
        #expect(player.faults.count == 1)
        let refused = try #require(file.steps.first { $0.refusedOperation != nil })
        #expect(refused.refusedOperation == 1)
        #expect(player.faults.first?.contains("position \(refused.refusedOperation ?? -1)") == true)
    }
}
