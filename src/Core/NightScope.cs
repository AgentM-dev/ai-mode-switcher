namespace ModeSwitcher.Core;

/// <summary>야간에 보류하는 작업의 종류. 규칙의 kind와 짝이 맞는다. 여기에 없는 종류는 항상 보류한다.</summary>
/// <param name="Wide">"넓게"에서 허용한다.</param>
/// <param name="Tonight">허용해도 야간 모드가 끝나면 다시 보류한다.</param>
public sealed record NightKind(string Id, string Name, string Note, bool Wide = false, bool Tonight = false);

/// <summary>AI 하나의 야간 허용 범위.</summary>
public sealed class NightScope
{
    public const string Basic = "basic", Wide = "wide", Custom = "custom";
    public static readonly NightKind[] Kinds =
    [
        new("push", "일반 push", "이미 있는 원격 기록에 이어서 올립니다.", Wide: true),
        new("edit", "외부 서비스에 만들기와 수정", "Notion, Figma, GitHub 등에 새로 만들거나 고칩니다.", Wide: true),
        new("unknown", "앱이 모르는 도구", "AI가 실행 허가를 요청했지만 안전한지 판단할 수 없는 도구입니다.", Wide: true),
        new("outside", "프로젝트 밖 파일 수정", "다른 폴더의 파일을 만들거나 덮어씁니다."),
        new("send", "외부로 전송, 삭제, 공유", "데이터를 보내거나 외부 서비스의 내용을 지우고 공유합니다."),
        new("discard", "저장 안 한 Git 변경 버리기", "커밋하지 않은 내용이나 브랜치가 사라집니다."),
        new("deploy", "배포", "서비스에 반영되거나 비용이 생길 수 있습니다.", Tonight: true),
        new("paid", "유료 생성", "생성할 때마다 비용이 생길 수 있습니다.", Tonight: true),
    ];
    public const string Always = "프로젝트 밖 삭제, 강제 push, Windows 설정 변경과 종료";

    public string Level { get; set; } = Basic;
    /// <summary>직접 설정에서 허용한 종류.</summary>
    public List<string> Allow { get; set; } = [];

    public bool Allows(string kind) => Kinds.FirstOrDefault(k => k.Id == kind) is { } k && Level switch { Wide => k.Wide, Custom => Allow.Contains(kind), _ => false };
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<NightKind> Allowed => Kinds.Where(k => Allows(k.Id));
    [System.Text.Json.Serialization.JsonIgnore] public string LevelName => Level switch { Wide => "넓게", Custom => "직접 설정", _ => "기본" };
}
