using NFe.Classes.Informacoes.Detalhe.Tributacao;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Estadual;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Estadual.Tipos;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Federal;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Federal.Tipos;
using WebSocketNFCeService.Domain.Models;

namespace WebSocketNFCeService.NFe.Mappers;

/// ICMS, PIS e COFINS de cada item: todos os CST e CSOSN do leiaute 4.00, menos
/// os de COMBUSTIVEL (02, 15, 53 e 61) e os de repasse entre UFs.
/// Conferencia: testes/ConferirIcms.
public static partial class PedidoToNFeMapper
{
    // A SEFAZ recusa os demais CST na NFC-e (Rejeicao 766).
    private static readonly string[] CstsDaNfce = { "00", "20", "40", "41", "60", "90" };
    private static readonly string[] CstsDaNfe = { "00", "10", "20", "30", "40", "41", "50", "51", "60", "70", "90" };
    private static readonly string[] ComStNaVenda = { "10", "30", "70", "201", "202", "203" };

    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    private static decimal? Ou(decimal v) => v > 0 ? v : null;

    /// Valor de uma tag em qualquer grupo de imposto; grupo sem a tag vale zero.
    private static decimal ValorDaTag(object grupo, string tag) =>
        grupo.GetType().GetProperty(tag)?.GetValue(grupo) is decimal v ? v : 0m;

    /// O que impede este item de sair, em portugues. Nulo = pode emitir.
    public static string? ProblemaNoIcms(ProdutoNFe p, int crt, int modelo)
    {
        if (p.Origem is < 0 or > 8) return $"origem da mercadoria inválida ({p.Origem})";
        if (new[] { p.AliquotaIcms, p.ReducaoBcIcms, p.AliquotaFcp, p.DiferimentoIcms, p.ReducaoBcSt, p.AliquotaIcmsSt, p.AliquotaFcpSt, p.AliquotaStRetida }.Any(v => v is < 0 or > 100)
            || p.MvaSt < 0 || p.BaseStRetida < 0 || p.IcmsStRetido < 0)
            return "percentual de ICMS fora de 0 a 100";

        // CSOSN tem a propria validacao, que ja existia (inclusive ST sem aliquota,
        // que lojas em producao tem no cadastro e nao pode passar a barrar).
        if (p.ImpostoInformado is { } i)
        {
            if (new[] { i.BaseIcms, i.ValorIcms, i.BaseSt, i.ValorSt, i.IpiDevolvido }.Any(v => v < 0) || i.PercentualDevolvido is < 0 or > 100)
                return "valores de imposto inválidos";
            // Sem a aliquota o grupo sai sem base nem valor, e o imposto sumiria calado.
            if ((i.ValorIcms > 0 && p.AliquotaIcms <= 0) || (i.ValorSt > 0 && p.AliquotaIcmsSt <= 0))
                return "informe a alíquota do imposto destacado";
        }
        if (UsaCsosn(crt)) return null;

        if (!CstsDaNfe.Contains(p.CstIcms))
            return $"CST de ICMS inválido ou em branco (CRT {crt}). Valores: {string.Join(", ", modelo == 55 ? CstsDaNfe : CstsDaNfce)}";
        if (modelo != 55 && !CstsDaNfce.Contains(p.CstIcms))
            return $"CST {p.CstIcms} só pode ser usado em NF-e. Na NFC-e use {string.Join(", ", CstsDaNfce)}";
        if (p.CstIcms is "20" or "70" && p.ReducaoBcIcms <= 0)
            return $"CST {p.CstIcms} exige o percentual de redução da base de cálculo";
        if (ComStNaVenda.Contains(p.CstIcms) && p.AliquotaIcmsSt <= 0)
            return $"CST {p.CstIcms} exige a alíquota do ICMS-ST";
        return null;
    }

    private static bool CobraSt(ProdutoNFe p, int modelo) =>
        modelo == 55 && p.AliquotaIcmsSt > 0 && (ComStNaVenda.Contains(p.CstIcms) || p.CstIcms is "90" or "900");

    /// O preco do cardapio e o que o cliente PAGA. Quando ha ST na venda, ela sai de
    /// dentro desse preco; somada por fora, a nota ficaria maior que o pagamento e a
    /// SEFAZ recusaria. Devolve copias: o pedido original nao muda.
    private static List<ProdutoNFe> SepararSt(List<ProdutoNFe> produtos, decimal[] descontos, int crt, int modelo) =>
        produtos.Select((original, i) =>
        {
            // Valor informado ja veio separado da mercadoria.
            if (original.ImpostoInformado is { } informado)
            {
                var copia = original.Copia();
                copia.ValorSt = R(informado.ValorSt);
                copia.ValorFcpSt = 0m;
                return copia;
            }
            if (!CobraSt(original, modelo)) return original;
            var p = original.Copia();
            var desconto = p.ValorDesconto + (descontos.Length > i ? descontos[i] : 0m);
            var pago = p.ValorTotal - desconto;

            // Tudo e proporcional ao valor da mercadoria, entao basta a conta sobre 1.
            var baseSt = (1 + p.MvaSt / 100) * (1 - p.ReducaoBcSt / 100);
            // No Simples nao ha ICMS proprio destacado: abate-se a aliquota interna.
            var proprio = UsaCsosn(crt) && p.CstIcms != "900"
                ? p.AliquotaIcmsSt / 100
                : (1 - p.ReducaoBcIcms / 100) * p.AliquotaIcms / 100;
            var fcpProprio = UsaCsosn(crt) ? 0m : (1 - p.ReducaoBcIcms / 100) * p.AliquotaFcp / 100;
            var st = Math.Max(0, baseSt * p.AliquotaIcmsSt / 100 - proprio);
            var fcpSt = Math.Max(0, baseSt * p.AliquotaFcpSt / 100 - fcpProprio);

            var mercadoria = pago / (1 + st + fcpSt);
            p.ValorSt = R(mercadoria * st);
            p.ValorFcpSt = R(mercadoria * fcpSt);
            p.ValorTotal = pago - p.ValorSt - p.ValorFcpSt + desconto;
            if (p.Quantidade > 0) p.ValorUnitario = p.ValorTotal / p.Quantidade;
            return p;
        }).ToList();

    /// Troca o que foi calculado pelo que a nota de origem destacou. So nas tags que
    /// o grupo ja traz: isento continua sem base, e item sem ST continua sem ST.
    private static void AplicarInformado(ICMSBasico grupo, ImpostoInformado i)
    {
        foreach (var (tag, valor) in new[] { ("vBC", i.BaseIcms), ("vICMS", i.ValorIcms), ("vBCST", i.BaseSt), ("vICMSST", i.ValorSt) })
        {
            var campo = grupo.GetType().GetProperty(tag);
            if (campo?.GetValue(grupo) is decimal) campo.SetValue(grupo, R(valor));
        }
    }

    private static ICMSBasico MapearIcms(ProdutoNFe prod, decimal totalDesconto, int crt)
    {
        var orig = (OrigemMercadoria)prod.Origem;
        var valor = R(prod.ValorTotal - totalDesconto);
        const DeterminacaoBaseIcms operacao = DeterminacaoBaseIcms.DbiValorOperacao;

        var vBC = R(valor * (1 - prod.ReducaoBcIcms / 100));
        var p = prod.AliquotaIcms;
        var vICMS = R(vBC * p / 100);
        var pRedBC = Ou(prod.ReducaoBcIcms);

        // FCP e ST so existem no XML quando informados.
        var pFCP = Ou(prod.AliquotaFcp);
        decimal? vFCP = pFCP is null ? null : R(vBC * prod.AliquotaFcp / 100);
        decimal? vBCFCP = pFCP is null ? null : vBC;

        var modBCST = prod.MvaSt > 0 ? DeterminacaoBaseIcmsSt.DbisMargemValorAgregado : DeterminacaoBaseIcmsSt.DbisValordaOperacao;
        var temSt = prod.ValorSt > 0;
        var pMVAST = Ou(prod.MvaSt);
        var pRedBCST = Ou(prod.ReducaoBcSt);
        var vBCST = temSt ? R(valor * (1 + prod.MvaSt / 100) * (1 - prod.ReducaoBcSt / 100)) : 0m;
        var pICMSST = temSt ? prod.AliquotaIcmsSt : 0m;
        var pFCPST = temSt ? Ou(prod.AliquotaFcpSt) : null;
        decimal? vFCPST = pFCPST is null ? null : prod.ValorFcpSt;
        decimal? vBCFCPST = pFCPST is null ? null : vBCST;

        // ICMS que deixou de ser cobrado: a aliquota sobre a parte sem tributo.
        // indDeduzDeson 0 = o preco nao baixou, entao o total da nota nao muda.
        var deixouDeCobrar = prod.CstIcms is "30" or "40" or "41" or "50" ? R(valor * p / 100) : R(valor * p / 100) - vICMS;
        var desonera = prod.MotivoDesoneracao > 0 && deixouDeCobrar > 0;
        decimal? vICMSDeson = desonera ? deixouDeCobrar : null;
        MotivoDesoneracaoIcms? motDesICMS = desonera ? (MotivoDesoneracaoIcms)prod.MotivoDesoneracao : null;
        DeduzDesoneracaoNoProduto? indDeduzDeson = desonera ? DeduzDesoneracaoNoProduto.NaoDeduz : null;

        // ST retida la atras: valores por unidade do cadastro x quantidade.
        var temRetida = prod.BaseStRetida > 0;
        decimal? vBCSTRet = temRetida ? R(prod.BaseStRetida * prod.Quantidade) : null;
        decimal? pST = temRetida ? prod.AliquotaStRetida : null;
        decimal? vICMSSTRet = temRetida ? R(prod.IcmsStRetido * prod.Quantidade) : null;
        // ICMS efetivo: o que seria devido sem a ST. Algumas UFs exigem.
        var efetivo = p > 0;
        decimal? pRedBCEfet = efetivo ? prod.ReducaoBcIcms : null;
        decimal? vBCEfet = efetivo ? vBC : null;
        decimal? pICMSEfet = efetivo ? p : null;
        decimal? vICMSEfet = efetivo ? vICMS : null;

        if (UsaCsosn(crt))
        {
            var csosn = (Csosnicms)Enum.Parse(typeof(Csosnicms), $"Csosn{prod.CstIcms}");
            var vCred = R(valor * p / 100);

            return prod.CstIcms switch
            {
                "101" => new ICMSSN101 { orig = orig, CSOSN = csosn, pCredSN = p, vCredICMSSN = vCred },
                "102" or "103" or "300" or "400" => new ICMSSN102 { orig = orig, CSOSN = csosn },
                "201" => new ICMSSN201
                {
                    orig = orig, CSOSN = csosn, modBCST = modBCST, pMVAST = pMVAST, pRedBCST = pRedBCST,
                    vBCST = vBCST, pICMSST = pICMSST, vICMSST = prod.ValorSt,
                    vBCFCPST = vBCFCPST, pFCPST = pFCPST, vFCPST = vFCPST,
                    pCredSN = p, vCredICMSSN = vCred
                },
                "202" or "203" => new ICMSSN202
                {
                    orig = orig, CSOSN = csosn, modBCST = modBCST, pMVAST = pMVAST, pRedBCST = pRedBCST,
                    vBCST = vBCST, pICMSST = pICMSST, vICMSST = prod.ValorSt,
                    vBCFCPST = vBCFCPST, pFCPST = pFCPST, vFCPST = vFCPST
                },
                "500" => new ICMSSN500
                {
                    orig = orig, CSOSN = csosn, vBCSTRet = vBCSTRet, pST = pST, vICMSSTRet = vICMSSTRet,
                    pRedBCEfet = pRedBCEfet, vBCEfet = vBCEfet, pICMSEfet = pICMSEfet, vICMSEfet = vICMSEfet
                },
                "900" => new ICMSSN900
                {
                    orig = orig, CSOSN = csosn, modBC = operacao, vBC = vBC, pRedBC = pRedBC, pICMS = p, vICMS = vICMS,
                    modBCST = temSt ? modBCST : null, pMVAST = temSt ? pMVAST : null, pRedBCST = temSt ? pRedBCST : null,
                    vBCST = temSt ? vBCST : null, pICMSST = temSt ? pICMSST : null, vICMSST = temSt ? prod.ValorSt : null,
                    vBCFCPST = vBCFCPST, pFCPST = pFCPST, vFCPST = vFCPST
                },
                _ => throw new ArgumentException($"CSOSN inválido para Simples Nacional: {prod.CstIcms}")
            };
        }

        var cst = (Csticms)Enum.Parse(typeof(Csticms), $"Cst{prod.CstIcms}");

        switch (prod.CstIcms)
        {
            case "00":
                return new ICMS00 { orig = orig, CST = cst, modBC = operacao, vBC = valor, pICMS = p, vICMS = R(valor * p / 100), pFCP = pFCP, vFCP = pFCP is null ? null : R(valor * prod.AliquotaFcp / 100) };
            case "10":
                return new ICMS10
                {
                    orig = orig, CST = cst, modBC = operacao, vBC = vBC, pICMS = p, vICMS = vICMS, vBCFCP = vBCFCP, pFCP = pFCP, vFCP = vFCP,
                    modBCST = modBCST, pMVAST = pMVAST, pRedBCST = pRedBCST, vBCST = vBCST, pICMSST = pICMSST, vICMSST = prod.ValorSt,
                    vBCFCPST = vBCFCPST, pFCPST = pFCPST, vFCPST = vFCPST
                };
            case "20":
                return new ICMS20
                {
                    orig = orig, CST = cst, modBC = operacao, pRedBC = prod.ReducaoBcIcms, vBC = vBC, pICMS = p, vICMS = vICMS,
                    vBCFCP = vBCFCP, pFCP = pFCP, vFCP = vFCP, vICMSDeson = vICMSDeson, motDesICMS = motDesICMS, indDeduzDeson = indDeduzDeson
                };
            case "30":
                return new ICMS30
                {
                    orig = orig, CST = cst, modBCST = modBCST, pMVAST = pMVAST, pRedBCST = pRedBCST, vBCST = vBCST, pICMSST = pICMSST,
                    vICMSST = prod.ValorSt, vBCFCPST = vBCFCPST, pFCPST = pFCPST, vFCPST = vFCPST,
                    vICMSDeson = vICMSDeson, motDesICMS = motDesICMS, indDeduzDeson = indDeduzDeson
                };
            case "40" or "41" or "50":
                return new ICMS40 { orig = orig, CST = cst, vICMSDeson = vICMSDeson, motDesICMS = motDesICMS, indDeduzDeson = indDeduzDeson };
            case "51":
            {
                var diferido = R(vICMS * prod.DiferimentoIcms / 100);
                return new ICMS51
                {
                    orig = orig, CST = cst, modBC = operacao, pRedBC = pRedBC, vBC = vBC, pICMS = p, vICMSOp = vICMS,
                    pDif = prod.DiferimentoIcms, vICMSDif = diferido, vICMS = vICMS - diferido, vBCFCP = vBCFCP, pFCP = pFCP, vFCP = vFCP
                };
            }
            // ST ja recolhida antes pelo fornecedor: nao ha imposto nesta venda.
            case "60":
                return new ICMS60
                {
                    orig = orig, CST = cst, vBCSTRet = vBCSTRet, pST = pST, vICMSSTRet = vICMSSTRet,
                    pRedBCEfet = pRedBCEfet, vBCEfet = vBCEfet, pICMSEfet = pICMSEfet, vICMSEfet = vICMSEfet
                };
            case "70":
                return new ICMS70
                {
                    orig = orig, CST = cst, modBC = operacao, pRedBC = prod.ReducaoBcIcms, vBC = vBC, pICMS = p, vICMS = vICMS,
                    vBCFCP = vBCFCP, pFCP = pFCP, vFCP = vFCP,
                    modBCST = modBCST, pMVAST = pMVAST, pRedBCST = pRedBCST, vBCST = vBCST, pICMSST = pICMSST, vICMSST = prod.ValorSt,
                    vBCFCPST = vBCFCPST, pFCPST = pFCPST, vFCPST = vFCPST,
                    vICMSDeson = vICMSDeson, motDesICMS = motDesICMS, indDeduzDeson = indDeduzDeson
                };
            // Outras: sem aliquota, so o codigo; com aliquota, destaca base e valor.
            case "90":
            {
                var i90 = new ICMS90 { orig = orig, CST = cst, vICMSDeson = vICMSDeson, motDesICMS = motDesICMS, indDeduzDeson = indDeduzDeson };
                if (p > 0)
                {
                    i90.modBC = operacao; i90.vBC = vBC; i90.pRedBC = pRedBC; i90.pICMS = p; i90.vICMS = vICMS;
                    i90.vBCFCP = vBCFCP; i90.pFCP = pFCP; i90.vFCP = vFCP;
                }
                if (temSt)
                {
                    i90.modBCST = modBCST; i90.pMVAST = pMVAST; i90.pRedBCST = pRedBCST; i90.vBCST = vBCST; i90.pICMSST = pICMSST; i90.vICMSST = prod.ValorSt;
                    i90.vBCFCPST = vBCFCPST; i90.pFCPST = pFCPST; i90.vFCPST = vFCPST;
                }
                return i90;
            }
            default:
                throw new ArgumentException($"CST de ICMS não suportado: {prod.CstIcms}");
        }
    }

    // Cada faixa de CST tem o SEU grupo no esquema: 07 (isenta) dentro de PISOutr,
    // como saia antes, e recusado pela SEFAZ. No 03 a aliquota e em R$ por unidade.
    private static PISBasico MapearPis(ProdutoNFe prod, decimal vBC)
    {
        var cst = (CSTPIS)Enum.Parse(typeof(CSTPIS), $"pis{prod.CstPis}");
        var valor = R(vBC * prod.AliquotaPis / 100);
        return prod.CstPis switch
        {
            "01" or "02" => new PISAliq { CST = cst, vBC = vBC, pPIS = prod.AliquotaPis, vPIS = valor },
            "03" => new PISQtde { CST = cst, qBCProd = prod.Quantidade, vAliqProd = prod.AliquotaPis, vPIS = R(prod.Quantidade * prod.AliquotaPis) },
            "04" or "05" or "06" or "07" or "08" or "09" => new PISNT { CST = cst },
            _ => new PISOutr { CST = cst, vBC = vBC, pPIS = prod.AliquotaPis, vPIS = valor }
        };
    }

    private static COFINSBasico MapearCofins(ProdutoNFe prod, decimal vBC)
    {
        var cst = (CSTCOFINS)Enum.Parse(typeof(CSTCOFINS), $"cofins{prod.CstCofins}");
        var valor = R(vBC * prod.AliquotaCofins / 100);
        return prod.CstCofins switch
        {
            "01" or "02" => new COFINSAliq { CST = cst, vBC = vBC, pCOFINS = prod.AliquotaCofins, vCOFINS = valor },
            "03" => new COFINSQtde { CST = cst, qBCProd = prod.Quantidade, vAliqProd = prod.AliquotaCofins, vCOFINS = R(prod.Quantidade * prod.AliquotaCofins) },
            "04" or "05" or "06" or "07" or "08" or "09" => new COFINSNT { CST = cst },
            _ => new COFINSOutr { CST = cst, vBC = vBC, pCOFINS = prod.AliquotaCofins, vCOFINS = valor }
        };
    }
}
