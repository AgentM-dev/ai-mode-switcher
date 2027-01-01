using System.Text.Json.Serialization;

namespace ModeSwitcher.Core;

/// <summary>
/// 네이티브로 컴파일한 훅은 실행 중에 형식을 분석할 수 없어 JSON 변환 코드를 빌드할 때 미리 만든다.
/// 훅이 새 파일 형식을 읽거나 쓰게 되면 여기에 추가한다. 앱은 기존 방식을 그대로 쓴다.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppState))]
[JsonSerializable(typeof(LogEntry))]
[JsonSerializable(typeof(PendingList))]
[JsonSerializable(typeof(SessionList))]
[JsonSerializable(typeof(SlotList))]
[JsonSerializable(typeof(JobList))]
[JsonSerializable(typeof(AskList))]
[JsonSerializable(typeof(RuleSet))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
[JsonSerializable(typeof(string))]
public partial class HookJson : JsonSerializerContext;
