using System.Text.Json.Serialization;

namespace WebSocketNFCeService.Domain.Models;

public class ProdutoNFe
{
    [JsonPropertyName("codigo")]
    public string Codigo { get; set; } = string.Empty;

    [JsonPropertyName("codigoBarras")]
    public string? CodigoBarras { get; set; }

    [JsonPropertyName("descricao")]
    public string Descricao { get; set; } = string.Empty;

    [JsonPropertyName("ncm")]
    public string Ncm { get; set; } = string.Empty;

    /// Obrigatorio na SEFAZ quando o item tem ICMS-ST (CST 60). Vazio = tag omitida.
    [JsonPropertyName("cest")]
    public string? Cest { get; set; }

    [JsonPropertyName("cfop")]
    public string Cfop { get; set; } = string.Empty;

    [JsonPropertyName("unidade")]
    public string Unidade { get; set; } = "UN";

    [JsonPropertyName("quantidade")]
    public decimal Quantidade { get; set; }

    [JsonPropertyName("valorUnitario")]
    public decimal ValorUnitario { get; set; }

    [JsonPropertyName("valorTotal")]
    public decimal ValorTotal { get; set; }

    [JsonPropertyName("valorDesconto")]
    public decimal ValorDesconto { get; set; }

    [JsonPropertyName("valorFrete")]
    public decimal ValorFrete { get; set; }

    [JsonPropertyName("valorSeguro")]
    public decimal ValorSeguro { get; set; }

    [JsonPropertyName("valorOutrasDespesas")]
    public decimal ValorOutrasDespesas { get; set; }

    [JsonPropertyName("cstIcms")]
    public string CstIcms { get; set; } = "00";

    [JsonPropertyName("aliquotaIcms")]
    public decimal AliquotaIcms { get; set; }

    // ── ICMS completo (1.3.13). Todos opcionais: payload antigo deixa em 0/vazio
    // e o item sai como sempre saiu. Percentuais de 0 a 100. ─────────────────
    /// 0 a 8 (nacional, importada...). Tag `orig`.
    [JsonPropertyName("origem")]
    public int Origem { get; set; }

    /// Reducao da base (pRedBC): CST 20 e 70, e opcional no 51, 90 e CSOSN 900.
    [JsonPropertyName("reducaoBcIcms")]
    public decimal ReducaoBcIcms { get; set; }

    /// Fundo de Combate a Pobreza da operacao propria.
    [JsonPropertyName("aliquotaFcp")]
    public decimal AliquotaFcp { get; set; }

    /// Percentual diferido (CST 51).
    [JsonPropertyName("diferimentoIcms")]
    public decimal DiferimentoIcms { get; set; }

    // Substituicao tributaria cobrada NESTA venda (CST 10/30/70/90, CSOSN 201/202/203/900).
    [JsonPropertyName("mvaSt")]
    public decimal MvaSt { get; set; }

    [JsonPropertyName("reducaoBcSt")]
    public decimal ReducaoBcSt { get; set; }

    [JsonPropertyName("aliquotaIcmsSt")]
    public decimal AliquotaIcmsSt { get; set; }

    [JsonPropertyName("aliquotaFcpSt")]
    public decimal AliquotaFcpSt { get; set; }

    // ST ja retida na compra (CST 60 / CSOSN 500). Valores em R$ POR UNIDADE.
    [JsonPropertyName("baseStRetida")]
    public decimal BaseStRetida { get; set; }

    [JsonPropertyName("aliquotaStRetida")]
    public decimal AliquotaStRetida { get; set; }

    [JsonPropertyName("icmsStRetido")]
    public decimal IcmsStRetido { get; set; }

    /// motDesICMS. 0 = sem desoneracao.
    [JsonPropertyName("motivoDesoneracao")]
    public int MotivoDesoneracao { get; set; }

    /// cBenef: codigo de beneficio fiscal da UF.
    [JsonPropertyName("codigoBeneficio")]
    public string? CodigoBeneficio { get; set; }

    // Calculados pelo mapper: a ST que estava dentro do preco de venda.
    [JsonIgnore]
    public decimal ValorSt { get; set; }

    [JsonIgnore]
    public decimal ValorFcpSt { get; set; }

    /// Nulo = o imposto e calculado aqui, pelas aliquotas. Preenchido = devolucao e
    /// complementar, que repetem os valores da nota de origem.
    [JsonPropertyName("impostoInformado")]
    public ImpostoInformado? ImpostoInformado { get; set; }

    public ProdutoNFe Copia() => (ProdutoNFe)MemberwiseClone();

    [JsonPropertyName("cstPis")]
    public string CstPis { get; set; } = "01";

    [JsonPropertyName("aliquotaPis")]
    public decimal AliquotaPis { get; set; }

    [JsonPropertyName("cstCofins")]
    public string CstCofins { get; set; } = "01";

    [JsonPropertyName("aliquotaCofins")]
    public decimal AliquotaCofins { get; set; }

    // ── IBS/CBS (Reforma Tributária — NT 2025.002) ──────────────────────────
    // Opt-in: só é mapeado para o grupo <IBSCBS> se CstIbsCbs vier preenchido.
    // Produto sem esses campos emite exatamente como antes (só ICMS/PIS/COFINS).
    // As alíquotas vêm no payload (configuração/contador), nunca hardcoded aqui.

    // CST do IBS/CBS (ex.: "000" = tributação integral). Ver enum CST da lib.
    [JsonPropertyName("cstIbsCbs")]
    public string? CstIbsCbs { get; set; }

    // Código de Classificação Tributária (cClassTrib) — ex.: "000001".
    [JsonPropertyName("cClassTrib")]
    public string? CClassTrib { get; set; }

    // Alíquota do IBS Estadual (%).
    [JsonPropertyName("aliquotaIbsUf")]
    public decimal AliquotaIbsUf { get; set; }

    // Alíquota do IBS Municipal (%).
    [JsonPropertyName("aliquotaIbsMun")]
    public decimal AliquotaIbsMun { get; set; }

    // Alíquota da CBS (%).
    [JsonPropertyName("aliquotaCbs")]
    public decimal AliquotaCbs { get; set; }

    // Reducao de aliquota (pRedAliq, 0 a 100, em %) do IBS estadual, do IBS
    // municipal e da CBS. 0 = sem reducao: o grupo gRed nao e enviado. Com
    // reducao, a nota leva gRed {pRedAliq, pAliqEfet} e o valor do tributo usa
    // a aliquota efetiva. Payloads antigos nao trazem o campo (fica 0).
    [JsonPropertyName("reducaoIbsUf")]
    public decimal ReducaoIbsUf { get; set; }

    [JsonPropertyName("reducaoIbsMun")]
    public decimal ReducaoIbsMun { get; set; }

    [JsonPropertyName("reducaoCbs")]
    public decimal ReducaoCbs { get; set; }

    /// Rastreabilidade por lote (grupo `rastro`). Opcional; um item pode ter
    /// mais de um lote quando a quantidade vendida veio de lotes diferentes.
    [JsonPropertyName("lotes")]
    public List<LoteProduto>? Lotes { get; set; }
}

/// Valores prontos do item. As aliquotas continuam nos campos do produto.
public class ImpostoInformado
{
    [JsonPropertyName("baseIcms")]
    public decimal BaseIcms { get; set; }

    [JsonPropertyName("valorIcms")]
    public decimal ValorIcms { get; set; }

    [JsonPropertyName("baseSt")]
    public decimal BaseSt { get; set; }

    [JsonPropertyName("valorSt")]
    public decimal ValorSt { get; set; }

    /// IPI devolvido: soma no total da nota (grupo impostoDevol).
    [JsonPropertyName("ipiDevolvido")]
    public decimal IpiDevolvido { get; set; }

    /// Quanto da mercadoria do item esta voltando, de 0 a 100.
    [JsonPropertyName("percentualDevolvido")]
    public decimal PercentualDevolvido { get; set; }
}
