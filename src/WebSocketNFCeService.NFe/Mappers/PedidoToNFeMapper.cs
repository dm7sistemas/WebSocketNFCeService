using DFe.Classes.Entidades;
using DFe.Classes.Flags;
using NFe.Classes;
using NFe.Classes.Informacoes;
using NFe.Classes.Informacoes.Detalhe;
using NFe.Classes.Informacoes.Detalhe.Tributacao;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Estadual;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Estadual.Tipos;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Federal;
using NFe.Classes.Informacoes.Detalhe.Tributacao.Federal.Tipos;
using NFe.Classes.Informacoes.Emitente;
using NFe.Classes.Informacoes.Identificacao;
using NFe.Classes.Informacoes.Identificacao.Tipos;
using NFe.Classes.Informacoes.Pagamento;
using NFe.Classes.Informacoes.Total;
using NFe.Classes.Informacoes.Destinatario;
using NFe.Classes.Informacoes.Transporte;
using NFe.Classes.Informacoes.Cobranca;
using NFe.Classes.Informacoes.Observacoes;
using DFe.Classes;
using WebSocketNFCeService.Domain.Models;
using NFeNFe = global::NFe.Classes.NFe;
// IBS/CBS (Reforma Tributária — NT 2025.002). Aliases pra evitar ambiguidade
// entre os grupos de item e os de total, e com o CST de outros tributos.
using IbsCbsItem = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.IBSCBS;
using GIbsCbs = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.InformacoesIbsCbs.gIBSCBS;
using GIbsUf = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.InformacoesIbsCbs.InformacoesIbs.gIBSUF;
using GIbsMun = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.InformacoesIbsCbs.InformacoesIbs.gIBSMun;
using GCbsItem = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.InformacoesIbsCbs.InformacoesCbs.gCBS;
using CstIbsCbsEnum = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.Tipos.CST;
using GRedIbsCbs = NFe.Classes.Informacoes.Detalhe.Tributacao.Compartilhado.InformacoesIbsCbs.gRed;
using IbsCbsTot =NFe.Classes.Informacoes.Total.IbsCbs.IBSCBSTot;
using GIbsTot = NFe.Classes.Informacoes.Total.IbsCbs.Ibs.gIBS;
using GIbsUfTot = NFe.Classes.Informacoes.Total.IbsCbs.Ibs.gIBSUFTotal;
using GIbsMunTot = NFe.Classes.Informacoes.Total.IbsCbs.Ibs.gIBSMunTotal;
using GCbsTot = NFe.Classes.Informacoes.Total.IbsCbs.Cbs.gCBSTotal;

namespace WebSocketNFCeService.NFe.Mappers;

public static partial class PedidoToNFeMapper
{
    /// CSOSN so para CRT 1 (Simples) e 4 (MEI). CRT 2 (Simples com excesso de
    /// sublimite) recolhe o ICMS por fora do DAS e usa CST, como o regime normal:
    /// CSOSN com CRT 2 e a Rejeicao 591 da SEFAZ.
    public static bool UsaCsosn(int crt) => crt is 1 or 4;

    public static NFeNFe Mapear(PedidoNFe pedido)
    {
        var nfe = new NFeNFe();
        var emitente = pedido.Emitente!;
        var destinatario = pedido.Destinatario;

        var globalDiscount = pedido.NFe?.ValorDesconto ?? 0m;
        var distributedDiscounts = CalcularDescontosDistribuidos(pedido.Produtos, globalDiscount);
        pedido = pedido.ComProdutos(SepararSt(pedido.Produtos, distributedDiscounts, emitente.Crt, pedido.NFe?.Modelo ?? 65));

        nfe.infNFe = new infNFe
        {
            versao = "4.00",
            ide = MapearIdentificacao(pedido),
            emit = MapearEmitente(emitente),
            dest = destinatario is not null &&
                    (!string.IsNullOrWhiteSpace(destinatario.Cpf) ||
                     !string.IsNullOrWhiteSpace(destinatario.Cnpj))
                 ? MapearDestinatario(destinatario) : null,
            transp = MapearTransporte(pedido.Transporte),
            pag = new List<pag> { MapearPagamento(pedido, distributedDiscounts) },
            total = new total
            {
                ICMSTot = new ICMSTot()
            }
        };

        // Os dois grupos abaixo ficam NULOS quando nao vieram -- nota sem fatura e
        // sem observacao e valida, e era assim que este servico sempre emitiu.
        nfe.infNFe.cobr = MapearCobranca(pedido.Cobranca);
        nfe.infNFe.infAdic = MapearInformacoesAdicionais(pedido.InformacoesAdicionais);

        var tpAmb = pedido.Ambiente.Equals("producao", StringComparison.OrdinalIgnoreCase)
            ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;
        var detalhes = MapearProdutos(pedido.Produtos, distributedDiscounts, tpAmb, emitente.Crt);
        nfe.infNFe.det = detalhes;
        nfe.infNFe.total.ICMSTot = CalcularICMSTot(pedido, distributedDiscounts, detalhes);
        // IBS/CBS: só adiciona o total se algum item trouxe o grupo (opt-in).
        nfe.infNFe.total.IBSCBSTot = CalcularIbsCbsTot(detalhes);

        return nfe;
    }

    private static decimal[] CalcularDescontosDistribuidos(List<ProdutoNFe> produtos, decimal globalDiscount)
    {
        var distributedDiscounts = new decimal[produtos.Count];
        if (globalDiscount <= 0 || produtos.Count == 0) return distributedDiscounts;

        var totalProdutos = produtos.Sum(p => p.ValorTotal);
        if (totalProdutos > 0)
        {
            decimal allocatedDiscount = 0m;
            for (int i = 0; i < produtos.Count - 1; i++)
            {
                var itemDiscount = Math.Round(globalDiscount * (produtos[i].ValorTotal / totalProdutos), 2);
                distributedDiscounts[i] = itemDiscount;
                allocatedDiscount += itemDiscount;
            }
            distributedDiscounts[produtos.Count - 1] = globalDiscount - allocatedDiscount;
        }
        return distributedDiscounts;
    }

    private static ide MapearIdentificacao(PedidoNFe pedido)
    {
        var emitente = pedido.Emitente!;
        var dadosNfe = pedido.NFe!;
        var estado = ObterEstado(emitente.Uf);

        // NT 2020.006: quando o comprador NAO esta presente, a SEFAZ exige junto
        // o indicador de intermediador -- a nota tem que dizer se a venda veio de
        // plataforma propria ou de marketplace. Sem a tag, rejeita com "NF-e sem
        // indicativo do intermediador", que foi o que aconteceu na primeira
        // emissao de NF-e (indPres 9, entrega).
        //
        // Aqui e SEMPRE 0: a venda nasce no proprio restaurante (PDV/site do
        // AZFood), nunca em marketplace de terceiro. O dia em que existir NF-e de
        // pedido iFood, este e o ponto que muda -- vira 1 mais o grupo
        // infIntermed com o CNPJ do intermediador.
        //
        // Venda presencial (indPres 1, o caso da NFC-e) NAO leva a tag: informar
        // onde nao se aplica e outra rejeicao. Por isso o null -- a propriedade e
        // anulavel, e o `indIntermedSpecified` da biblioteca (somente leitura)
        // deriva dela para decidir se a tag entra no XML.
        var compradorAusente = dadosNfe.PresencaComprador is 2 or 3 or 4 or 9;

        return new ide
        {
            cUF = estado,
            cNF = CodigoNumerico(dadosNfe),
            natOp = dadosNfe.NaturezaOperacao,
            mod = dadosNfe.Modelo == 55 ? ModeloDocumento.NFe : ModeloDocumento.NFCe,
            serie = dadosNfe.Serie,
            nNF = dadosNfe.Numero,
            dhEmi = DateTime.Now,
            tpNF = dadosNfe.TipoOperacao == 0 ? TipoNFe.tnEntrada : TipoNFe.tnSaida,
            idDest = DeterminarIdDest(pedido),
            cMunFG = emitente.CodigoMunicipio,
            tpImp = dadosNfe.Modelo == 55 ? TipoImpressao.tiRetrato : TipoImpressao.tiNFCe,
            tpEmis = TipoEmissao.teNormal,
            tpAmb = pedido.Ambiente.Equals("producao", StringComparison.OrdinalIgnoreCase)
                ? TipoAmbiente.Producao : TipoAmbiente.Homologacao,
            finNFe = (FinalidadeNFe)dadosNfe.Finalidade,
            indFinal = dadosNfe.ConsumidorFinal == 1
                ? ConsumidorFinal.cfConsumidorFinal : ConsumidorFinal.cfNao,
            indPres = (PresencaComprador)dadosNfe.PresencaComprador,
            indIntermed = compradorAusente ? IndicadorIntermediador.iiSemIntermediador : null,
            NFref = dadosNfe.NotasReferenciadas is { Count: > 0 } notas
                ? notas.Select(chave => new NFref { refNFe = SoDigitos(chave) }).ToList() : null,
            procEmi = ProcessoEmissao.peAplicativoContribuinte,
            verProc = "WebSocketNFCe 1.0"
        };
    }

    // idDest da NF-e depende da UF do destinatário: interna, interestadual ou
    // exterior. A NFC-e (modelo 65) é sempre operação interna.
    private static DestinoOperacao DeterminarIdDest(PedidoNFe pedido)
    {
        if (pedido.NFe!.Modelo != 55)
            return DestinoOperacao.doInterna;

        var ufEmit = pedido.Emitente?.Uf?.Trim().ToUpperInvariant();
        var ufDest = pedido.Destinatario?.Uf?.Trim().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(ufDest))
            return DestinoOperacao.doInterna;

        if (ufDest is "EX" or "EXTERIOR")
            return DestinoOperacao.doExterior;

        return string.Equals(ufEmit, ufDest, StringComparison.Ordinal)
            ? DestinoOperacao.doInterna
            : DestinoOperacao.doInterestadual;
    }

    private static emit MapearEmitente(Emitente emitente)
    {
        var estado = ObterEstado(emitente.Uf);

        return new emit
        {
            CNPJ = emitente.Cnpj,
            IE = string.IsNullOrWhiteSpace(emitente.InscricaoEstadual) ? string.Empty
                : new string(emitente.InscricaoEstadual.Where(char.IsDigit).ToArray()),
            xNome = emitente.RazaoSocial,
            xFant = emitente.NomeFantasia,
            CRT = (CRT)emitente.Crt,
            enderEmit = new enderEmit
            {
                xLgr = emitente.Logradouro,
                nro = emitente.Numero,
                xCpl = emitente.Complemento,
                xBairro = emitente.Bairro,
                cMun = emitente.CodigoMunicipio,
                xMun = emitente.Municipio,
                UF = estado,
                CEP = emitente.Cep?.Replace("-", "").Replace(".", ""),
                fone = ConverterTelefone(emitente.Telefone),
                cPais = 1058,
                xPais = "BRASIL"
            }
        };
    }

    // ── Grupos exclusivos da NF-e ───────────────────────────────────────────
    //
    // Os tres sao OPCIONAIS por decisao: quem nao mandar continua emitindo como
    // sempre. Nenhum deles derruba a nota por ausencia.

    /// Aceita "2026-09-15" e "2026-09-15T00:00:00Z". Data invalida vira null, e
    /// quem chamou decide o que fazer -- nunca uma data inventada em silencio.
    private static DateTime? ParseData(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return null;
        return DateTime.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeLocal,
            out var d) ? d.Date : null;
    }

    private static string? SoDigitos(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : new string(valor.Where(char.IsDigit).ToArray());

    /// `transp` SEMPRE existe no XML -- o que muda e a modalidade. Sem grupo
    /// informado, mantem 9 (sem frete), que e o que este servico fazia fixo.
    private static transp MapearTransporte(Transporte? t)
    {
        var mapeado = new transp
        {
            modFrete = t?.ModalidadeFrete is int m && Enum.IsDefined(typeof(ModalidadeFrete), m)
                ? (ModalidadeFrete)m
                : ModalidadeFrete.mfSemFrete
        };

        if (t is null) return mapeado;

        var tr = t.Transportadora;
        if (tr is not null &&
            (!string.IsNullOrWhiteSpace(tr.Nome) || !string.IsNullOrWhiteSpace(tr.Cnpj) || !string.IsNullOrWhiteSpace(tr.Cpf)))
        {
            mapeado.transporta = new transporta
            {
                xNome = tr.Nome,
                // CNPJ e CPF sao mutuamente exclusivos no schema: mandar os dois
                // rejeita a nota.
                CNPJ = SoDigitos(tr.Cnpj),
                CPF = string.IsNullOrWhiteSpace(tr.Cnpj) ? SoDigitos(tr.Cpf) : null,
                IE = SoDigitos(tr.InscricaoEstadual),
                xEnder = tr.Endereco,
                xMun = tr.Municipio,
                UF = tr.Uf
            };
        }

        if (!string.IsNullOrWhiteSpace(t.Placa))
        {
            mapeado.veicTransp = new veicTransp
            {
                placa = t.Placa.Replace("-", "").Trim().ToUpperInvariant(),
                UF = t.UfPlaca,
                RNTC = t.Rntc
            };
        }

        if (t.Volumes is { Count: > 0 })
        {
            mapeado.vol = t.Volumes
                .Select(v => new vol
                {
                    qVol = v.Quantidade,
                    esp = v.Especie,
                    marca = v.Marca,
                    nVol = v.Numeracao,
                    pesoL = v.PesoLiquido,
                    pesoB = v.PesoBruto
                })
                .ToList();
        }

        return mapeado;
    }

    /// A SEFAZ confere que a soma das duplicatas bate com o valor liquido da
    /// fatura. Por isso a fatura e DERIVADA das duplicatas quando nao vier
    /// pronta: essa conta nunca deve depender de quem chamou.
    private static cobr? MapearCobranca(Cobranca? c)
    {
        if (c is null) return null;

        var duplicatas = (c.Duplicatas ?? new List<Duplicata>())
            .Where(d => d.Valor > 0)
            .ToList();

        if (duplicatas.Count == 0 && c.Fatura is null) return null;

        var soma = duplicatas.Sum(d => d.Valor);

        return new cobr
        {
            fat = new fat
            {
                nFat = c.Fatura?.Numero,
                vOrig = c.Fatura?.ValorOriginal ?? (soma > 0 ? soma : null),
                vDesc = c.Fatura?.ValorDesconto,
                vLiq = c.Fatura?.ValorLiquido ?? (soma > 0 ? soma : null)
            },
            dup = duplicatas.Count == 0
                ? null
                : duplicatas
                    .Select((d, i) => new dup
                    {
                        // SEMPRE a posicao, com 3 algarismos -- o que vier em
                        // `Numero` e ignorado de proposito. A SEFAZ so aceita
                        // 001, 002, 003 em sequencia; "01", "1840/1" ou uma lacuna
                        // voltam como "Numero da parcela invalido ou nao
                        // informado", e cada recusa conta para o bloqueio de
                        // consumo indevido. GRAVETOS, 12/09/2026.
                        nDup = (i + 1).ToString("000"),
                        dVenc = ParseData(d.Vencimento),
                        vDup = d.Valor
                    })
                    .ToList()
        };
    }

    // O codigo do AZFood so vale se for exatamente 8 digitos e diferente do
    // numero da nota (a SEFAZ recusa cNF = nNF); qualquer outra coisa, sorteia.
    internal static string CodigoNumerico(DadosNFe dados)
    {
        var doAzfood = (dados.CodigoNumerico ?? "").Trim();
        if (doAzfood.Length == 8 && doAzfood.All(char.IsDigit) && doAzfood[0] != '0' && int.Parse(doAzfood) != dados.Numero)
            return doAzfood;
        return new Random().Next(10000000, 99999999).ToString();
    }

    private static infAdic? MapearInformacoesAdicionais(InformacoesAdicionais? i)
    {
        if (i is null) return null;
        if (string.IsNullOrWhiteSpace(i.Complementar) && string.IsNullOrWhiteSpace(i.Fisco)) return null;

        return new infAdic
        {
            infCpl = TextoDoSchema(i.Complementar, 5000),
            infAdFisco = TextoDoSchema(i.Fisco, 2000)
        };
    }

    // Uma linha so, sem espaco nas pontas e dentro do tamanho do schema.
    //
    // Os dois campos sao TString: quebra de linha e tabulacao sao caracteres de
    // controle e reprovam o XML inteiro na validacao. `Trim()` so tirava as
    // pontas -- um Enter entre duas frases passava, e foi o que derrubou a nota
    // no GRAVETOS em 11/09/2026. O Split sem separador quebra em QUALQUER espaco
    // em branco (inclusive \r, \n e \t), e o Join devolve tudo com um espaco so.
    private static string? TextoDoSchema(string? texto, int maximo)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var umaLinha = string.Join(" ", texto.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return umaLinha.Length > maximo ? umaLinha.Substring(0, maximo).TrimEnd() : umaLinha;
    }

    private static dest MapearDestinatario(Destinatario destinatario)
    {
        var dest = new dest(VersaoServico.Versao400)
        {
            // Em branco vira NULO, e nulo nao entra no XML. A tag vazia e o que a
            // SEFAZ recusa no schema ("the value '' is invalid"); a tag ausente e
            // valida na NFC-e com CPF/CNPJ. A NF-e exige nome -- quem barra e o
            // Validar do handler, antes de gastar uma tentativa na SEFAZ.
            xNome = string.IsNullOrWhiteSpace(destinatario.Nome) ? null : destinatario.Nome.Trim(),
            indIEDest = (indIEDest)destinatario.IndicadorIE
        };

        // A IE so vai com indIEDest = 1 (contribuinte). Com 2 (isento) ou 9 (nao
        // contribuinte), informar a IE e outra rejeicao -- mesma regra que o
        // emitente e a transportadora ja seguiam, e que so o destinatario nao
        // tinha.
        if (destinatario.IndicadorIE == 1)
            dest.IE = SoDigitos(destinatario.InscricaoEstadual);

        if (!string.IsNullOrWhiteSpace(destinatario.Logradouro) &&
            !string.IsNullOrWhiteSpace(destinatario.Municipio) &&
            destinatario.CodigoMunicipio > 0)
        {
            dest.enderDest = new enderDest
            {
                xLgr = destinatario.Logradouro,
                nro = destinatario.Numero,
                xCpl = destinatario.Complemento,
                xBairro = destinatario.Bairro,
                cMun = destinatario.CodigoMunicipio,
                xMun = destinatario.Municipio,
                UF = destinatario.Uf,
                CEP = destinatario.Cep?.Replace("-", "").Replace(".", ""),
                fone = ConverterTelefone(destinatario.Telefone)
            };
        }

        // So digitos, como a transportadora ja fazia: "123.456.789-09" copiado de
        // um cadastro passava direto e o XML saia com a mascara.
        if (!string.IsNullOrWhiteSpace(destinatario.Cpf))
            dest.CPF = SoDigitos(destinatario.Cpf);
        else if (!string.IsNullOrWhiteSpace(destinatario.Cnpj))
            dest.CNPJ = SoDigitos(destinatario.Cnpj);

        return dest;
    }

    private static List<det> MapearProdutos(List<ProdutoNFe> produtos, decimal[] distributedDiscounts, TipoAmbiente tpAmb, int crt)
    {
        var detalhes = new List<det>();

        for (int i = 0; i < produtos.Count; i++)
        {
            var prod = produtos[i];
            var item = i + 1;
            var distDesc = distributedDiscounts.Length > i ? distributedDiscounts[i] : 0m;
            var totalDesconto = prod.ValorDesconto + distDesc;

            var produtoNfe = new prod
            {
                cProd = prod.Codigo,
                xProd = item == 1 && tpAmb == TipoAmbiente.Homologacao
                    ? "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"
                    : prod.Descricao,
                NCM = prod.Ncm,
                CFOP = int.Parse(prod.Cfop),
                uCom = prod.Unidade,
                qCom = prod.Quantidade,
                vUnCom = prod.ValorUnitario,
                vProd = prod.ValorTotal,
                uTrib = prod.Unidade,
                qTrib = prod.Quantidade,
                vUnTrib = prod.ValorUnitario,
                indTot = IndicadorTotal.ValorDoItemCompoeTotalNF,
                vDesc = totalDesconto,
                vFrete = prod.ValorFrete,
                vSeg = prod.ValorSeguro,
                vOutro = prod.ValorOutrasDespesas
            };

            // Rastreabilidade por lote. So entra quando veio -- item sem lote sai
            // exatamente como antes.
            if (prod.Lotes is { Count: > 0 })
            {
                produtoNfe.rastro = prod.Lotes
                    .Select(l => new rastro
                    {
                        nLote = l.Numero,
                        qLote = l.Quantidade,
                        dFab = ParseData(l.Fabricacao) ?? DateTime.Today,
                        dVal = ParseData(l.Validade) ?? DateTime.Today,
                        cAgreg = string.IsNullOrWhiteSpace(l.CodigoAgregacao) ? null : l.CodigoAgregacao
                    })
                    .ToList();
            }

            if (!string.IsNullOrWhiteSpace(prod.Cest)) produtoNfe.CEST = prod.Cest;
            if (!string.IsNullOrWhiteSpace(prod.CodigoBeneficio)) produtoNfe.cBenef = prod.CodigoBeneficio;

            produtoNfe.cEAN = !string.IsNullOrWhiteSpace(prod.CodigoBarras) ? prod.CodigoBarras : "SEM GTIN";
            produtoNfe.cEANTrib = !string.IsNullOrWhiteSpace(prod.CodigoBarras) ? prod.CodigoBarras : "SEM GTIN";

            var det = new det
            {
                nItem = item,
                prod = produtoNfe,
                imposto = new imposto
                {
                    ICMS = new ICMS
                    {
                        TipoICMS = MapearIcms(prod, totalDesconto, crt)
                    },
                    PIS = new PIS
                    {
                        TipoPIS = MapearPis(prod, prod.ValorTotal - totalDesconto)
                    },
                    COFINS = new COFINS
                    {
                        TipoCOFINS = MapearCofins(prod, prod.ValorTotal - totalDesconto)
                    },
                    // IBS/CBS: só preenchido se o produto trouxe CstIbsCbs (opt-in).
                    IBSCBS = MapearIbsCbs(prod, prod.ValorTotal - totalDesconto)
                }
            };

            if (prod.ImpostoInformado is { } informado)
            {
                AplicarInformado(det.imposto.ICMS.TipoICMS, informado);
                if (informado.IpiDevolvido > 0)
                    det.impostoDevol = new impostoDevol
                    {
                        pDevol = R(informado.PercentualDevolvido),
                        IPI = new IPIDevolvido { vIPIDevol = R(informado.IpiDevolvido) }
                    };
            }

            detalhes.Add(det);
        }

        return detalhes;
    }

    // Monta o grupo <IBSCBS> do item (Reforma Tributária). Retorna null quando o
    // produto não trouxe CstIbsCbs — nesse caso a nota sai como antes (sem IBS/CBS).
    // As alíquotas (IBS UF, IBS Municipal, CBS) vêm do payload/configuração.
    private static IbsCbsItem? MapearIbsCbs(ProdutoNFe prod, decimal vBc)
    {
        if (string.IsNullOrWhiteSpace(prod.CstIbsCbs)) return null;

        // Com reducao, o tributo e calculado sobre a aliquota EFETIVA
        // (aliquota x (1 - reducao/100)) e o grupo gRed vai na nota.
        var redUf = ReducaoValida(prod.ReducaoIbsUf);
        var redMun = ReducaoValida(prod.ReducaoIbsMun);
        var redCbs = ReducaoValida(prod.ReducaoCbs);
        var efetUf = AliquotaEfetiva(prod.AliquotaIbsUf, redUf);
        var efetMun = AliquotaEfetiva(prod.AliquotaIbsMun, redMun);
        var efetCbs = AliquotaEfetiva(prod.AliquotaCbs, redCbs);

        var vIbsUf = Math.Round(vBc * efetUf / 100m, 2);
        var vIbsMun = Math.Round(vBc * efetMun / 100m, 2);
        var vCbs = Math.Round(vBc * efetCbs / 100m, 2);

        return new IbsCbsItem
        {
            CST = (CstIbsCbsEnum)Enum.Parse(typeof(CstIbsCbsEnum), $"Cst{prod.CstIbsCbs}"),
            cClassTrib = prod.CClassTrib,
            gIBSCBS = new GIbsCbs
            {
                vBC = vBc,
                gIBSUF = new GIbsUf
                {
                    pIBSUF = prod.AliquotaIbsUf,
                    gRed = redUf > 0 ? new GRedIbsCbs { pRedAliq = redUf, pAliqEfet = efetUf } : null,
                    vIBSUF = vIbsUf
                },
                gIBSMun = new GIbsMun
                {
                    pIBSMun = prod.AliquotaIbsMun,
                    gRed = redMun > 0 ? new GRedIbsCbs { pRedAliq = redMun, pAliqEfet = efetMun } : null,
                    vIBSMun = vIbsMun
                },
                vIBS = vIbsUf + vIbsMun,
                gCBS = new GCbsItem
                {
                    pCBS = prod.AliquotaCbs,
                    gRed = redCbs > 0 ? new GRedIbsCbs { pRedAliq = redCbs, pAliqEfet = efetCbs } : null,
                    vCBS = vCbs
                }
            }
        };
    }

    // Reducao fora de 0..100 (ou negativa) nao existe: vira 0 (sem reducao) ou 100.
    internal static decimal ReducaoValida(decimal reducao) =>
        reducao <= 0m ? 0m : Math.Min(reducao, 100m);

    // pAliqEfet = aliquota x (1 - reducao/100), 4 casas (limite do layout).
    internal static decimal AliquotaEfetiva(decimal aliquota, decimal reducao) =>
        Math.Round(aliquota * (1m - reducao / 100m), 4);

    // Totais <IBSCBSTot> — soma os valores dos itens que têm o grupo IBS/CBS.
    // Retorna null se nenhum item tiver (mantém a nota antiga sem o total).
    private static IbsCbsTot? CalcularIbsCbsTot(List<det> detalhes)
    {
        var comIbsCbs = detalhes
            .Where(d => d.imposto?.IBSCBS?.gIBSCBS is not null)
            .Select(d => d.imposto.IBSCBS.gIBSCBS)
            .ToList();
        if (comIbsCbs.Count == 0) return null;

        var vBc = comIbsCbs.Sum(g => g.vBC);
        var vIbsUf = comIbsCbs.Sum(g => g.gIBSUF?.vIBSUF ?? 0m);
        var vIbsMun = comIbsCbs.Sum(g => g.gIBSMun?.vIBSMun ?? 0m);
        var vCbs = comIbsCbs.Sum(g => g.gCBS?.vCBS ?? 0m);

        return new IbsCbsTot
        {
            vBCIBSCBS = vBc,
            gIBS = new GIbsTot
            {
                gIBSUF = new GIbsUfTot { vIBSUF = vIbsUf },
                gIBSMun = new GIbsMunTot { vIBSMun = vIbsMun },
                vIBS = vIbsUf + vIbsMun
            },
            gCBS = new GCbsTot { vCBS = vCbs }
        };
    }

    private static pag MapearPagamento(PedidoNFe pedido, decimal[] distributedDiscounts)
    {
        var dadosNfe = pedido.NFe!;
        var cnpjEmitente = pedido.Emitente?.Cnpj ?? string.Empty;
        var pag = new pag
        {
            detPag = new List<detPag>()
        };

        if (dadosNfe.SemPagamento)
        {
            pag.detPag.Add(new detPag { tPag = FormaPagamento.fpSemPagamento, vPag = 0m });
            return pag;
        }

        if (dadosNfe.Parcelas is { Count: > 0 })
        {
            foreach (var parcela in dadosNfe.Parcelas)
            {
                var dp = new detPag
                {
                    tPag = (FormaPagamento)parcela.TipoPagamento,
                    vPag = parcela.Valor
                };
                if (FormaPagamentoRequerCard(parcela.TipoPagamento))
                {
                    dp.card = new card
                    {
                        tpIntegra = TipoIntegracaoPagamento.TipNaoIntegrado,
                        CNPJ = parcela.CnpjCredenciadora ?? dadosNfe.CnpjCredenciadora ?? cnpjEmitente,
                        tBand = ParseBandeira(parcela.BandeiraCartao),
                        cAut = parcela.CodigoAutorizacao
                    };
                }
                pag.detPag.Add(dp);
            }
        }
        else
        {
            var dp = new detPag
            {
                tPag = (FormaPagamento)dadosNfe.TipoPagamento,
                vPag = dadosNfe.ValorPagamento
            };
            if (FormaPagamentoRequerCard(dadosNfe.TipoPagamento))
            {
                dp.card = new card
                {
                    tpIntegra = TipoIntegracaoPagamento.TipNaoIntegrado,
                    CNPJ = dadosNfe.CnpjCredenciadora ?? cnpjEmitente,
                    cAut = dadosNfe.CodigoAutorizacao
                };
            }
            pag.detPag.Add(dp);
        }

        var totalPago = pag.detPag.Sum(p => p.vPag);
        var produtos = pedido.Produtos;
        var vNF = 0m;
        for (int i = 0; i < produtos.Count; i++)
        {
            var prod = produtos[i];
            var distDesc = distributedDiscounts.Length > i ? distributedDiscounts[i] : 0m;
            vNF += (prod.ValorTotal - (prod.ValorDesconto + distDesc) + prod.ValorSt + prod.ValorFcpSt + prod.ValorFrete + prod.ValorSeguro + prod.ValorOutrasDespesas);
        }
        pag.vTroco = totalPago > vNF ? totalPago - vNF : 0m;

        return pag;
    }

    private static ICMSTot CalcularICMSTot(PedidoNFe pedido, decimal[] distributedDiscounts, List<det> detalhes)
    {
        var produtos = pedido.Produtos;
        var vProd = produtos.Sum(p => p.ValorTotal);
        var vFrete = produtos.Sum(p => p.ValorFrete);
        var vSeg = produtos.Sum(p => p.ValorSeguro);
        
        var vDesc = 0m;

        for (int i = 0; i < produtos.Count; i++)
        {
            var prod = produtos[i];
            var distDesc = distributedDiscounts.Length > i ? distributedDiscounts[i] : 0m;
            var totalDescontoItem = prod.ValorDesconto + distDesc;

            vDesc += totalDescontoItem;
        }

        // Soma o que foi DESTACADO em cada item (isento e ST nao entram na base):
        // a SEFAZ confere cada total contra os itens.
        var grupos = detalhes.Select(d => (object)d.imposto.ICMS.TipoICMS).ToList();
        decimal Soma(string campo) => grupos.Sum(x => ValorDaTag(x, campo));
        var vST = Soma("vICMSST");
        var vFCPST = Soma("vFCPST");

        var vOutro = produtos.Sum(p => p.ValorOutrasDespesas);
        var vIPIDevol = detalhes.Sum(d => d.impostoDevol?.IPI.vIPIDevol ?? 0m);
        var vNF = vProd - vDesc + vST + vFCPST + vFrete + vSeg + vOutro + vIPIDevol;

        return new ICMSTot
        {
            vBC = Soma("vBC"),
            vICMS = Soma("vICMS"),
            vICMSDeson = Soma("vICMSDeson"),
            vFCP = Soma("vFCP"),
            vBCST = Soma("vBCST"),
            vST = vST,
            vFCPST = vFCPST,
            vFCPSTRet = 0,
            vProd = vProd,
            vFrete = vFrete,
            vSeg = vSeg,
            vDesc = vDesc,
            vII = 0,
            vIPI = 0,
            vIPIDevol = vIPIDevol,
            vPIS = detalhes.Sum(d => ValorDaTag(d.imposto.PIS.TipoPIS, "vPIS")),
            vCOFINS = detalhes.Sum(d => ValorDaTag(d.imposto.COFINS.TipoCOFINS, "vCOFINS")),
            vOutro = vOutro,
            vNF = vNF
        };
    }

    private static long? ConverterTelefone(string? telefone)
    {
        if (string.IsNullOrWhiteSpace(telefone))
            return null;

        var digitos = new string(telefone.Where(char.IsDigit).ToArray());
        if (digitos.Length == 0)
            return null;

        return long.Parse(digitos);
    }

    internal static Estado ObterEstado(string uf)
    {
        var sigla = uf.ToUpperInvariant();
        return sigla switch
        {
            "AC" => Estado.AC,
            "AL" => Estado.AL,
            "AP" => Estado.AP,
            "AM" => Estado.AM,
            "BA" => Estado.BA,
            "CE" => Estado.CE,
            "DF" => Estado.DF,
            "ES" => Estado.ES,
            "GO" => Estado.GO,
            "MA" => Estado.MA,
            "MT" => Estado.MT,
            "MS" => Estado.MS,
            "MG" => Estado.MG,
            "PA" => Estado.PA,
            "PB" => Estado.PB,
            "PR" => Estado.PR,
            "PE" => Estado.PE,
            "PI" => Estado.PI,
            "RJ" => Estado.RJ,
            "RN" => Estado.RN,
            "RS" => Estado.RS,
            "RO" => Estado.RO,
            "RR" => Estado.RR,
            "SC" => Estado.SC,
            "SP" => Estado.SP,
            "SE" => Estado.SE,
            "TO" => Estado.TO,
            _ => throw new ArgumentException($"UF inválida: {uf}")
        };
    }

    private static BandeiraCartao ParseBandeira(string? bandeira)
    {
        if (string.IsNullOrWhiteSpace(bandeira)) return BandeiraCartao.bcOutros;
        return bandeira.ToLowerInvariant() switch
        {
            "visa" => BandeiraCartao.bcVisa,
            "mastercard" or "master" => BandeiraCartao.bcMasterCard,
            "amex" or "americanexpress" => BandeiraCartao.bcAmericanExpress,
            "sorocred" => BandeiraCartao.bcSorocred,
            "diners" or "dinersclub" => BandeiraCartao.bcDinersClub,
            "elo" => BandeiraCartao.Elo,
            "hipercard" => BandeiraCartao.Hipercard,
            "aura" => BandeiraCartao.Aura,
            "cabal" => BandeiraCartao.Cabal,
            "alelo" => BandeiraCartao.Alelo,
            "banescard" => BandeiraCartao.BanesCard,
            "calcard" => BandeiraCartao.CalCard,
            "credz" => BandeiraCartao.Credz,
            "discover" => BandeiraCartao.Discover,
            "goodcard" => BandeiraCartao.GoodCard,
            "greencard" => BandeiraCartao.GreenCard,
            "hiper" => BandeiraCartao.Hiper,
            "jcb" => BandeiraCartao.JcB,
            "mais" => BandeiraCartao.Mais,
            "maxvan" => BandeiraCartao.MaxVan,
            "policard" => BandeiraCartao.Policard,
            "redecompras" => BandeiraCartao.RedeCompras,
            "sodexo" => BandeiraCartao.Sodexo,
            "valecard" => BandeiraCartao.ValeCard,
            "verocheque" => BandeiraCartao.Verocheque,
            "vr" => BandeiraCartao.VR,
            "ticket" => BandeiraCartao.Ticket,
            _ => BandeiraCartao.bcOutros
        };
    }

    private static bool FormaPagamentoRequerCard(int tPag)
    {
        // tPag que levam o grupo card:
        // 3=Cartão Crédito, 4=Cartão Débito,
        // 17=PIX Dinâmico, 18=TED, 19=Fidelidade, 20=PIX Estático,
        // 21=Crédito em Loja, 22=PagEletrônico, 23=PIX Automático, 24=TEF
        //
        // O 5 SAIU. E o fiado do AZFood (conta corrente / crediario da propria
        // loja): nao passa por maquininha nem instituicao de pagamento, e a SEFAZ
        // recusou a NF-e do periodo da conta corrente com o card junto --
        // "Rejeicao: Tipo de pagamento nao aceita o grupo de cartoes ou boletos"
        // (19/09/2026).
        return tPag is 3 or 4 or >= 17 and <= 24;
    }
}
