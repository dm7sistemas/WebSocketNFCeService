using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using NFe.Utils.NFe;
using WebSocketNFCeService;
using WebSocketNFCeService.Domain.Models;
using WebSocketNFCeService.NFe.Mappers;

XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
var falhas = 0;

var pasta = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(pasta, "WebSocketNFCeService.sln"))) pasta = Path.GetDirectoryName(pasta.TrimEnd('\\'))!;
var esquemas = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
esquemas.Add(ns.NamespaceName, Path.Combine(pasta, "src", "WebSocketNFCeService.NFe", "Schemas", "nfe_v4.00.xsd"));

var validar = typeof(NFeWebSocketHandler).GetMethod("Validar", BindingFlags.NonPublic | BindingFlags.Static)!;
List<string> Recusas(PedidoNFe p) => ((List<ErroNFe>)validar.Invoke(null, new object?[] { p })!).Select(e => e.Mensagem).ToList();

void Conferir(string nome, bool ok, string detalhe = "")
{
    if (!ok) falhas++;
    Console.WriteLine($"{(ok ? "ok   " : "FALHA")} {nome}{(ok || detalhe == "" ? "" : " -> " + detalhe)}");
}

ProdutoNFe Item(string cst, decimal valor, decimal aliquota = 0, string cfop = "5102") => new()
{
    Codigo = "1", Descricao = "ITEM " + cst, Ncm = "21069090", Cfop = cfop, Quantidade = 1,
    ValorUnitario = valor, ValorTotal = valor, CstIcms = cst, AliquotaIcms = aliquota, CstPis = "99", CstCofins = "49"
};

PedidoNFe Pedido(int crt, params ProdutoNFe[] itens) => new()
{
    Id = "t", Ambiente = "homologacao",
    Emitente = new() { Cnpj = "11222333000181", RazaoSocial = "TESTE", NomeFantasia = "TESTE", InscricaoEstadual = "110042490114",
        Logradouro = "RUA A", Numero = "1", Bairro = "CENTRO", CodigoMunicipio = 3550308, Municipio = "SAO PAULO", Uf = "SP", Cep = "01001000", Crt = crt },
    Produtos = itens.ToList(),
    NFe = new() { Numero = 1, Serie = 1, Modelo = 65, NaturezaOperacao = "VENDA", Finalidade = 1, ConsumidorFinal = 1, PresencaComprador = 1,
        Parcelas = new() { new() { TipoPagamento = 1, Valor = itens.Sum(i => i.ValorTotal) } } }
};

// Gera o XML e confere: esquema oficial e total igual a soma dos itens.
XElement? Nota(string nome, PedidoNFe pedido)
{
    try
    {
        var recusas = Recusas(pedido);
        if (recusas.Count > 0) { Conferir(nome, false, string.Join(" | ", recusas)); return null; }
        var xml = XDocument.Parse(PedidoToNFeMapper.Mapear(pedido).ObterXmlString());
        var erros = new List<string>();
        // Sem certificado nao ha assinatura nem chave: so esses avisos sao esperados.
        xml.Validate(esquemas, (_, e) => { if (!e.Message.Contains("Signature") && !e.Message.Contains("'Id'") && !e.Message.Contains("cDV") && !e.Message.Contains("cNF")) erros.Add(e.Message); });
        Conferir(nome + ": esquema da SEFAZ", erros.Count == 0, string.Join(" | ", erros));
        var r = xml.Root!;
        decimal Soma(string tag) => r.Descendants(ns + "det").Descendants(ns + "ICMS").Descendants(ns + tag).Sum(x => decimal.Parse(x.Value, CultureInfo.InvariantCulture));
        decimal Total(string tag) => decimal.Parse(r.Descendants(ns + "ICMSTot").Elements(ns + tag).First().Value, CultureInfo.InvariantCulture);
        // A gorjeta solta vira produto no handler, que este teste nao passa.
        var pago = pedido.NFe!.SemPagamento ? pedido.Produtos.Sum(p => p.ValorTotal - p.ValorDesconto + p.ValorFrete + p.ValorSeguro + p.ValorOutrasDespesas + (p.ImpostoInformado?.ValorSt ?? 0) + (p.ImpostoInformado?.IpiDevolvido ?? 0))
            : pedido.NFe.Parcelas!.Sum(x => x.Valor) - pedido.NFe.ValorGorjeta;
        Conferir($"{nome}: total da nota = pago pelo cliente", Total("vNF") == pago, $"nota {Total("vNF")}, pago {pago}");
        foreach (var (tag, campo) in new[] { ("vPIS", "vPIS"), ("vCOFINS", "vCOFINS") })
            Conferir($"{nome}: {tag} do total = soma dos itens", r.Descendants(ns + "det").Descendants(ns + campo).Sum(x => decimal.Parse(x.Value, CultureInfo.InvariantCulture)) == Total(tag));
        Conferir($"{nome}: ST do total = soma dos itens", Soma("vICMSST") == Total("vST") && Soma("vBCST") == Total("vBCST") && Soma("vFCPST") == Total("vFCPST"));
        Conferir($"{nome}: FCP e desoneracao do total = soma dos itens", Soma("vFCP") == Total("vFCP") && Soma("vICMSDeson") == Total("vICMSDeson"));
        foreach (var tag in new[] { "vBC", "vICMS" })
            Conferir($"{nome}: {tag} do total = soma dos itens", Soma(tag) == Total(tag), $"itens {Soma(tag)}, total {Total(tag)}");
        return r;
    }
    catch (Exception ex) { Conferir(nome, false, (ex.InnerException ?? ex).Message); return null; }
}

// Payloads de verdade, montados pelo AZFood: dotnet run -- arquivo.json
foreach (var arquivo in args)
    foreach (var pedido in JsonSerializer.Deserialize<List<PedidoNFe>>(File.ReadAllText(arquivo))!)
        Console.WriteLine(Nota("payload " + pedido.Id, pedido)?.Descendants(ns + "infNFe").First());

// CRT 1 continua exatamente como era.
Nota("CRT 1 com CSOSN 102", Pedido(1, Item("102", 10m, 18m)));
Conferir("CRT 1 recusa CST 00", Recusas(Pedido(1, Item("00", 10m))).Count == 1);

foreach (var pis in new[] { "01", "02", "03", "04", "05", "06", "07", "08", "09", "49", "98", "99" })
{
    var item = Item("102", 10m);
    item.CstPis = item.CstCofins = pis;
    Nota($"PIS/COFINS {pis}", Pedido(1, item));
}

foreach (var crt in new[] { 2, 3 })
{
    var bebida = Item("60", 7.77m, 0, "5405");
    typeof(ProdutoNFe).GetProperty("Cest")?.SetValue(bebida, "0301100");
    var nota = Nota($"CRT {crt} com 00, 40, 60 e 90", Pedido(crt, Item("00", 10.05m, 12m), Item("00", 10.05m, 12m), Item("00", 3.37m, 12m), Item("40", 5m), bebida, Item("90", 4m)));
    Conferir($"CRT {crt}: vai na nota", nota?.Descendants(ns + "CRT").First().Value == crt.ToString());
    Conferir($"CRT {crt}: CEST vai no item com ST", nota?.Descendants(ns + "CEST").FirstOrDefault()?.Value == "0301100");
    Conferir($"CRT {crt}: isento e ST fora da base", nota?.Descendants(ns + "ICMSTot").Elements(ns + "vBC").First().Value == "23.47");
    Nota($"CRT {crt} com 90 e aliquota", Pedido(crt, Item("90", 10m, 4m)));
    Conferir($"CRT {crt} recusa CSOSN 102", Recusas(Pedido(crt, Item("102", 10m))).Count == 1);
    Conferir($"CRT {crt} recusa produto sem CST", Recusas(Pedido(crt, Item("", 10m))).Count == 1);
}

// Todos os codigos, com TODOS os campos preenchidos e so com o obrigatorio.
ProdutoNFe Cheio(string codigo, decimal valor = 33.33m)
{
    var i = Item(codigo, valor, 18m);
    i.Quantidade = 3; i.ValorUnitario = valor; i.ValorTotal = valor * 3; i.Origem = 2; i.Cest = "0301100"; i.CodigoBeneficio = "SP010830";
    i.ReducaoBcIcms = 33.33m; i.AliquotaFcp = 2; i.DiferimentoIcms = 40; i.MvaSt = 45.5m; i.ReducaoBcSt = 10; i.AliquotaIcmsSt = 18; i.AliquotaFcpSt = 2;
    i.BaseStRetida = 5; i.AliquotaStRetida = 18; i.IcmsStRetido = 0.9m; i.MotivoDesoneracao = 9;
    return i;
}
PedidoNFe Nfe(int crt, params ProdutoNFe[] itens)
{
    var p = Pedido(crt, itens);
    p.NFe!.Modelo = 55; p.NFe.PresencaComprador = 9;
    p.Destinatario = new() { Cnpj = "11444777000161", Nome = "CLIENTE", Logradouro = "RUA B", Numero = "2", Bairro = "CENTRO", CodigoMunicipio = 3550308, Municipio = "SAO PAULO", Uf = "SP", Cep = "01001000", IndicadorIE = 9 };
    return p;
}
string[] todos = { "00", "10", "20", "30", "40", "41", "50", "51", "60", "70", "90" };
foreach (var cst in todos)
{
    var desconto = Nfe(2, Cheio(cst), Item("00", 7m, 18));
    desconto.NFe!.ValorDesconto = 3.21m;
    desconto.NFe.Parcelas![0].Valor -= 3.21m;
    var nota = Nota($"NF-e CST {cst} completo com desconto", desconto);
    Conferir($"NF-e CST {cst}: codigo, origem e beneficio na nota", nota?.Descendants(ns + "ICMS").First().Descendants(ns + "CST").First().Value == cst
        && nota.Descendants(ns + "orig").First().Value == "2" && nota.Descendants(ns + "cBenef").First().Value == "SP010830");
    if (cst is "00" or "40" or "41" or "50" or "51" or "60" or "90") Nota($"NF-e CST {cst} so com o codigo", Nfe(3, Item(cst, 10m)));
    if (cst is "00" or "20" or "40" or "41" or "60" or "90") Nota($"NFC-e CST {cst} completo", Pedido(2, Cheio(cst)));
    else Conferir($"NFC-e recusa CST {cst}", Recusas(Pedido(2, Cheio(cst))).Any(m => m.Contains("só pode ser usado em NF-e")));
}
foreach (var csosn in new[] { "101", "102", "103", "201", "202", "203", "300", "400", "500", "900" })
{
    Nota($"NF-e CSOSN {csosn} completo", Nfe(1, Cheio(csosn)));
    Nota($"NFC-e CSOSN {csosn} so com o codigo", Pedido(1, Item(csosn, 10m)));
}
foreach (var (cst, falta) in new[] { ("20", "redução"), ("70", "redução"), ("10", "ICMS-ST"), ("30", "ICMS-ST") })
    Conferir($"CST {cst} sem {falta} e recusado antes da SEFAZ", Recusas(Nfe(2, Item(cst, 10m, 18))).Any(m => m.Contains(falta)));

// Contas feitas a mao. Base reduzida: 100 x (1 - 30%) = 70 x 12% = 8,40.
{
    var i = Item("20", 100m, 12m); i.ReducaoBcIcms = 30;
    var n = Nota("CST 20 conta", Pedido(2, i))!;
    Conferir("CST 20: base 70,00 e ICMS 8,40", n.Descendants(ns + "vBC").First().Value == "70.00" && n.Descendants(ns + "vICMS").First().Value == "8.40");
    // ST: mercadoria 100, MVA 50%, 18%: 150 x 18% - 100 x 18% = 9,00. Preco pago 109,00.
    var s = Item("10", 109m, 18m); s.MvaSt = 50; s.AliquotaIcmsSt = 18; s.Cest = "0301100";
    n = Nota("CST 10 conta", Nfe(2, s))!;
    Conferir("CST 10: mercadoria 100,00 + ST 9,00 = 109,00", n.Descendants(ns + "vProd").First().Value == "100.00" && n.Descendants(ns + "vICMSST").First().Value == "9.00");
    var f = Item("00", 100m, 18m); f.CstPis = f.CstCofins = "01"; f.AliquotaPis = 0.65m; f.AliquotaCofins = 3m;
    n = Nota("PIS/COFINS com aliquota", Pedido(3, f))!;
    Conferir("PIS 0,65 e COFINS 3,00 no total", n.Descendants(ns + "ICMSTot").Elements(ns + "vPIS").First().Value == "0.65" && n.Descendants(ns + "ICMSTot").Elements(ns + "vCOFINS").First().Value == "3.00");
}

// Devolucao, remessa, bonificacao e complementar.
const string origem = "35260911222333000181550010000000011000000017";
PedidoNFe Outra(int crt, int finalidade, int tipoOperacao, bool comOrigem, params ProdutoNFe[] itens)
{
    var p = Nfe(crt, itens);
    p.NFe!.Finalidade = finalidade; p.NFe.TipoOperacao = tipoOperacao; p.NFe.SemPagamento = true; p.NFe.Parcelas = null;
    p.NFe.PresencaComprador = finalidade == 2 ? 0 : 9;
    if (comOrigem) p.NFe.NotasReferenciadas = new() { origem };
    return p;
}
string? Tag(XElement? n, string tag) => n?.Descendants(ns + tag).FirstOrDefault()?.Value;
foreach (var (crt, cst) in new[] { (1, "900"), (2, "10"), (2, "70"), (3, "90") })
{
    var d = Item(cst, 100m, 18m, "5202"); d.ReducaoBcIcms = cst == "70" ? 10 : 0; d.AliquotaIcmsSt = 18; d.ValorDesconto = 5; d.ValorFrete = 2;
    d.ImpostoInformado = new() { BaseIcms = 97.01m, ValorIcms = 17.47m, BaseSt = 140.33m, ValorSt = 7.79m, IpiDevolvido = 3.25m, PercentualDevolvido = 50 };
    var n = Nota($"Devolucao ao fornecedor CRT {crt} CST {cst}", Outra(crt, 4, 1, true, d));
    Conferir($"  valores iguais aos da origem ({cst})", Tag(n, "vBC") == "97.01" && Tag(n, "vICMS") == "17.47" && Tag(n, "vBCST") == "140.33" && Tag(n, "vICMSST") == "7.79" && Tag(n, "vIPIDevol") == "3.25" && Tag(n, "vNF") == "108.04", $"{Tag(n, "vBC")} {Tag(n, "vICMS")} {Tag(n, "vBCST")} {Tag(n, "vICMSST")} {Tag(n, "vNF")}");
    Conferir($"  finalidade 4, origem e sem pagamento ({cst})", Tag(n, "finNFe") == "4" && Tag(n, "refNFe") == origem && Tag(n, "tPag") == "90" && Tag(n, "vPag") == "0.00" && Tag(n, "tpNF") == "1");
}
foreach (var (crt, cst) in new[] { (1, "102"), (1, "900"), (2, "00"), (2, "60") })
{
    var n = Nota($"Devolucao de cliente CRT {crt} CST {cst}", Outra(crt, 4, 0, true, Item(cst, 50m, 18m, "1202")));
    Conferir($"  e nota de entrada ({cst})", Tag(n, "tpNF") == "0");
}
Nota("Remessa Simples", Outra(1, 1, 1, false, Item("400", 80m, 0, "5915")));
Nota("Remessa CRT 2", Outra(2, 1, 1, false, Item("50", 80m, 0, "5915")));
Nota("Bonificacao", Outra(2, 1, 1, false, Item("00", 80m, 18m, "5910")));
Nota("Complementar de valor", Outra(2, 2, 1, true, Item("00", 12.5m, 18m)));
foreach (var (crt, cst) in new[] { (1, "900"), (2, "00"), (2, "90") })
{
    var c = Item(cst, 0m, 18m); c.Quantidade = 0; c.ImpostoInformado = new() { BaseIcms = 100, ValorIcms = 18 };
    var n = Nota($"Complementar so de ICMS CRT {crt} CST {cst}", Outra(crt, 2, 1, true, c));
    Conferir($"  total zero e ICMS 18,00 ({cst})", Tag(n, "vNF") == "0.00" && Tag(n, "vICMS") == "18.00");
}
Conferir("devolucao sem origem e recusada", Recusas(Outra(1, 4, 1, false, Item("900", 10m))).Any(m => m.Contains("nota de origem")));
Conferir("complementar sem origem e recusada", Recusas(Outra(1, 2, 1, false, Item("900", 10m))).Any(m => m.Contains("uma nota de origem") || m.Contains("só uma")));
{
    var z = Item("102", 0m); z.Quantidade = 0;
    Conferir("venda com quantidade zero continua recusada", Recusas(Nfe(1, z)).Count >= 2);
    var sem = Item("90", 10m); sem.ImpostoInformado = new() { ValorIcms = 5 };
    Conferir("imposto sem aliquota e recusado", Recusas(Outra(2, 4, 1, true, sem)).Any(m => m.Contains("alíquota")));
    var cupom = Outra(1, 4, 1, true, Item("900", 10m)); cupom.NFe!.Modelo = 65;
    Conferir("devolucao em NFC-e e recusada", Recusas(cupom).Any(m => m.Contains("modelo 55")));
}

Console.WriteLine(falhas == 0 ? "TUDO CERTO" : $"{falhas} FALHA(S)");
return falhas == 0 ? 0 : 1;
