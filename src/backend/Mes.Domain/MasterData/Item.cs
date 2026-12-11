using Mes.Domain.Common;

namespace Mes.Domain.MasterData;

/// <summary>품목. 코드 형식: 대문자·숫자·하이픈 3~30자.</summary>
public sealed class Item
{
    private Item() { Code = Name = RoutingCode = ""; }

    public Item(string code, string name, ItemType type, string routingCode)
    {
        Code = ValidateCode(code);
        Name = Guard.NotBlank(name, "품목명");
        Type = type;
        RoutingCode = Guard.NotBlank(routingCode, "라우팅");
        IsActive = true;
    }

    public string Code { get; private set; }
    public string Name { get; private set; }
    public ItemType Type { get; private set; }
    public string RoutingCode { get; private set; }
    public bool IsActive { get; private set; }

    public void Rename(string name) => Name = Guard.NotBlank(name, "품목명");

    public void Deactivate() => IsActive = false;

    public static string ValidateCode(string code)
    {
        code = Guard.NotBlank(code, "코드");
        if (code.Length is < 3 or > 30 || !code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '-' or '_'))
            throw new DomainException("invalid_code", $"코드 '{code}' 형식이 올바르지 않습니다(대문자·숫자·-_ 3~30자).");
        return code;
    }
}
