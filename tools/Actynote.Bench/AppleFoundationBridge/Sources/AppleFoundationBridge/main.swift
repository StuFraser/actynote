import Foundation
import FoundationModels

@Generable
struct Evidence {
    var segment_id: String
    var quote: String
}

@Generable
struct ActionPoint {
    var id: String
    var title: String
    var summary: String
    var owner: String
    var due: String
    var due_detail: String
    var evidence: [Evidence]
}

@Generable
struct Extraction {
    var action_points: [ActionPoint]
}

@Generable
struct MergeGroup {
    var keep: String
    var duplicates: [String]
}

@Generable
struct PossibleGroup {
    var ids: [String]
}

@Generable
struct Consolidation {
    var merges: [MergeGroup]
    var possible: [PossibleGroup]
}

struct Request: Decodable {
    let mode: String
    let model: String
    let prompt: String
}

func json(_ value: [String: Any]) -> String {
    let data = try! JSONSerialization.data(withJSONObject: value, options: [.sortedKeys])
    return String(data: data, encoding: .utf8)!
}

func reply(_ ok: Bool, model: String? = nil, response: String? = nil, error: String? = nil) -> String {
    var value: [String: Any] = ["ok": ok]
    if let model { value["model"] = model }
    if let response { value["response"] = response }
    if let error { value["error"] = error }
    return json(value)
}

let systemModel = SystemLanguageModel.default
var startup: [String: Any] = ["ok": systemModel.isAvailable, "contextSize": systemModel.contextSize]
if !systemModel.isAvailable { startup["error"] = "Apple Foundation Models are unavailable. Check device support, Apple Intelligence settings, and model download status." }
print(json(startup))
fflush(stdout)

while let line = readLine() {
    do {
        let request = try JSONDecoder().decode(Request.self, from: Data(line.utf8))
        guard systemModel.isAvailable else {
            throw NSError(domain: "ActynoteAppleFoundationBridge", code: 1,
                          userInfo: [NSLocalizedDescriptionKey: "Apple Intelligence Foundation Models are unavailable. Check device support, Apple Intelligence settings, and model download status."])
        }
        let session = LanguageModelSession()
        let output: String
        if request.mode == "extract" {
            let generated = try await session.respond(to: request.prompt, generating: Extraction.self)
            let result = generated.content
            output = json(["action_points": result.action_points.map { point in
                ["id": point.id, "title": point.title, "summary": point.summary, "owner": point.owner,
                 "due": point.due, "due_detail": point.due_detail,
                 "evidence": point.evidence.map { ["segment_id": $0.segment_id, "quote": $0.quote] }]
            }])
        } else if request.mode == "consolidate" {
            let generated = try await session.respond(to: request.prompt, generating: Consolidation.self)
            let result = generated.content
            output = json(["merges": result.merges.map { ["keep": $0.keep, "duplicates": $0.duplicates] },
                           "possible": result.possible.map { ["ids": $0.ids] }])
        } else {
            throw NSError(domain: "ActynoteAppleFoundationBridge", code: 2,
                          userInfo: [NSLocalizedDescriptionKey: "Unknown request mode: \(request.mode)"])
        }
        print(reply(true, model: request.model, response: output))
    } catch {
        print(reply(false, error: error.localizedDescription))
    }
    fflush(stdout)
}
