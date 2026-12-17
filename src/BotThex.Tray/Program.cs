namespace BotThex.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Documentação/teste: BotThex.Tray.exe --capturar-telas <pasta> → salva PNG das janelas e sai (não grava nada)
        if (args.Length == 2 && args[0] == "--capturar-telas")
        {
            ApplicationConfiguration.Initialize();
            var cfg = BotThex.Core.Config.BotConfig.Load();
            Directory.CreateDirectory(args[1]);
            // Acessos com dados FICTÍCIOS numa pasta de demonstração (não toca no registro real)
            cfg.PastaTrabalho = Path.Combine(args[1], "demo");
            var demo = new BotThex.Core.Acessos.AcessosServico(cfg);
            if (demo.Db.Listar().Count == 0) DadosDemo(demo.Db);
            var principal = new ProgressForm(cfg);
            principal.MostrarPagina(ProgressForm.Pagina.Acessos);
            principal.Acessos.Recarregar();
            foreach (var (nome, form) in new (string, Form)[]
                     { ("configuracoes", new ConfiguracoesForm(cfg)), ("execucao-manual", new ExecucaoManualForm(cfg, true)),
                       ("acessos", principal), ("unifi", new UnifiForm(cfg)), ("funcionario", new FuncionarioForm(demo, 365)), ("importar", ImportarDemo(demo, cfg)), ("login", new LoginForm()), ("imprimir", new ImprimirVouchersForm(cfg, demo, demo.Db.Ativos(BotThex.Core.Acessos.TipoAcesso.Hospede).Where(a => a.Reserva == "DEMO00003-00001").ToList(), "reserva DEMO00003-00001 (UH 0215)", salvarPreferencias: false)) })
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-5000, -5000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(args[1], nome + ".png"));
                form.Close();
            }
            // Vouchers impressos (páginas da prévia em PNG): a reserva de 3 pessoas em A4 e em cupom
            cfg.Acessos.RedeWifi = "Hotel-Hospedes";
            var reserva = demo.Db.Ativos(BotThex.Core.Acessos.TipoAcesso.Hospede).Where(a => a.Reserva == "DEMO00003-00001").ToList();
            foreach (var formato in new[] { "A4", "Cupom" })
            {
                cfg.Acessos.FormatoImpressao = formato;
                using var doc = new VoucherImpressao(reserva, cfg.Acessos);
                var ctl = new System.Drawing.Printing.PreviewPrintController();
                doc.PrintController = ctl;
                doc.Print();
                var paginas = ctl.GetPreviewPageInfo();
                for (var i = 0; i < Math.Min(paginas.Length, 1); i++)
                {
                    var img = paginas[i].Image;
                    var escala = formato == "A4" ? 1.0 : 2.0;
                    using var bmp = new Bitmap((int)(paginas[i].PhysicalSize.Width * escala), (int)(paginas[i].PhysicalSize.Height * escala));
                    using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.White); g.DrawImage(img, 0, 0, bmp.Width, bmp.Height); }
                    bmp.Save(Path.Combine(args[1], $"voucher-{formato.ToLowerInvariant()}.png"));
                }
            }
            cfg.Acessos.FormatoImpressao = "A4";
            // Fluxo real: abre em Relatórios e só depois troca para Acessos, em dois tamanhos de janela
            foreach (var (nome, tam) in new[] { ("fluxo", new Size(1176, 745)), ("fluxo-pequena", new Size(900, 560)) })
            {
                var j = new ProgressForm(cfg) { StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000), ShowInTaskbar = false, Size = tam };
                j.Show(); Application.DoEvents();
                Salvar(j, Path.Combine(args[1], nome + "-relatorios.png"));
                j.MostrarPagina(ProgressForm.Pagina.Acessos); j.Acessos.Recarregar(); Application.DoEvents();
                Salvar(j, Path.Combine(args[1], nome + "-acessos.png"));
                j.MostrarPagina(ProgressForm.Pagina.Sincronizacao); j.Sincronizacao.DefinirStatus("Sincronização automática a cada 240 min · última 17/12 09:39: 3 voucher(s) criado(s), 5 atualizado(s), 2 removido(s) · próxima 13:39", false); Application.DoEvents();
                Salvar(j, Path.Combine(args[1], nome + "-sincronizacao.png"));
                j.MostrarPagina(ProgressForm.Pagina.Historico); Application.DoEvents();
                Salvar(j, Path.Combine(args[1], nome + "-historico.png"));
                j.Close();
            }
            return;

            static void Salvar(Form f, string arq)
            {
                Application.DoEvents();
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                bmp.Save(arq);
            }
        }

        using var mutex = new Mutex(true, @"Local\BotThex.Tray", out var primeiro);
        ApplicationConfiguration.Initialize();
        if (!primeiro && !SubstituirInstanciaTravada(mutex)) return;

        Application.Run(new TrayApp());
        // Garante que o processo termina mesmo se algo em segundo plano (driver do navegador) ainda estiver preso
        Environment.Exit(0);
    }

    /// <summary>
    /// Já existe um robô aberto. Normalmente basta usar o ícone da bandeja; mas se a outra cópia travou sem ícone,
    /// o usuário pode encerrá-la daqui (pede login, como "Encerrar o robô") e esta assume.
    /// </summary>
    private static bool SubstituirInstanciaTravada(Mutex mutex)
    {
        var r = MessageBox.Show(
            "O Robô THEx já está rodando neste computador (ícone perto do relógio — pode estar na setinha ^ da bandeja).\n\n" +
            "Se o ícone não aparece em lugar nenhum, a outra cópia travou. Quer encerrá-la e abrir o robô de novo?",
            "Robô THEx", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes || !Sessao.Garantir()) return false;

        var eu = Environment.ProcessId;
        var caminho = Environment.ProcessPath;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("BotThex.Tray"))
        {
            try { if (p.Id != eu && string.Equals(p.MainModule?.FileName, caminho, StringComparison.OrdinalIgnoreCase)) p.Kill(entireProcessTree: true); }
            catch { /* sem acesso ou já saiu */ }
            finally { p.Dispose(); }
        }
        try
        {
            if (mutex.WaitOne(TimeSpan.FromSeconds(15))) return true;
        }
        catch (AbandonedMutexException) { return true; } // a outra cópia morreu segurando: agora é nossa
        MessageBox.Show("Não consegui encerrar a outra cópia do robô. Reinicie o computador ou encerre BotThex.Tray no Gerenciador de Tarefas.",
            "Robô THEx", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private static ImportarFuncionariosForm ImportarDemo(BotThex.Core.Acessos.AcessosServico demo, BotThex.Core.Config.BotConfig cfg)
    {
        var csv = Path.Combine(cfg.PastaTrabalho, "colaboradores-exemplo.csv");
        File.WriteAllText(csv, "Nome;Setor;Função;Email;Matrícula;Id\r\nBruno Exemplo Lima;Cozinha;Cozinheiro;;201;a1\r\nCarla Exemplo;Governança;Camareira;;202;a2\r\n" +
            "Carla Exemplo;Governança;Camareira;;202;a2\r\nFernanda Alves;Recepção;Recepcionista;;;\r\n;Bar;;;;\r\nDiego Exemplo;Bar;Barman;;204;a4\r\n", new System.Text.UTF8Encoding(true));
        var f = new ImportarFuncionariosForm(demo, 365, escolherAoAbrir: false);
        f.Carregar(csv);
        return f;
    }
    /// <summary>Pessoas inventadas, só para as capturas de tela.</summary>
    private static void DadosDemo(BotThex.Core.Acessos.AcessosDb db)
    {
        var hoje = DateOnly.FromDateTime(DateTime.Today);
        var n = 0;
        void H(string reserva, string uh, string nome, string sobrenome, int chegou, int sai, string codigo)
        {
            var a = new BotThex.Core.Acessos.Acesso
            {
                Tipo = BotThex.Core.Acessos.TipoAcesso.Hospede, Nome = nome, Sobrenome = sobrenome,
                Identificacao = BotThex.Core.Acessos.AcessosServico.Identificacao(nome, sobrenome), Chave = $"{reserva}|{n++}",
                Reserva = reserva, Uh = uh, Chegada = hoje.AddDays(chegou), Partida = hoje.AddDays(sai), RemoverEm = hoje.AddDays(sai + 1),
                UltimoVisto = hoje, VoucherId = Guid.NewGuid().ToString(), VoucherCodigo = codigo, CriadoEm = DateTime.Now.AddDays(chegou), CriadoPor = "robô",
            };
            db.Inserir(a);
            db.Evento("Voucher criado", a.Id, $"Hóspede {a.Identificacao} · reserva {reserva} · UH {uh} · voucher {a.CodigoFormatado}", "robô", DateTime.Today.AddDays(chegou).AddHours(14));
        }
        H("DEMO00001-00001", "0402", "Ana Paula", "Rodrigues", -2, 1, "4827130956");
        H("DEMO00001-00001", "0402", "Carlos", "Rodrigues", -2, 1, "5521093847");
        H("DEMO00002-00001", "0311", "Marina", "Souza Lima", -1, 2, "7730194625");
        H("DEMO00003-00001", "0215", "João", "Pereira", 0, 3, "1092847563");
        H("DEMO00003-00001", "0215", "Luiza", "Pereira", 0, 3, "3348105729");
        H("DEMO00003-00001", "0215", "Pedro", "Pereira", 0, 3, "9902817364");
        var f = new BotThex.Core.Acessos.Acesso
        {
            Tipo = BotThex.Core.Acessos.TipoAcesso.Funcionario, Nome = "Fernanda", Sobrenome = "Alves", Identificacao = "fernanda.alves",
            Documento = "123.456.789-00", Setor = "Recepção", RemoverEm = hoje.AddDays(300), VoucherId = Guid.NewGuid().ToString(),
            VoucherCodigo = "6610293847", CriadoEm = DateTime.Now.AddDays(-65), CriadoPor = "ti",
        };
        db.Inserir(f);
        db.Evento("Funcionário cadastrado", f.Id, "fernanda.alves · setor Recepção", "admin (ti)", DateTime.Today.AddDays(-2).AddHours(9));
        // Movimentos inventados da última semana, para o painel de Histórico
        var rnd = new Random(7);
        for (var d = -6; d <= 0; d++)
        {
            var dia = DateTime.Today.AddDays(d);
            for (var k = 0; k < rnd.Next(4, 14); k++) db.Evento("Voucher criado", null, "Hóspede demo", "robô", dia.AddHours(7 + k % 12).AddMinutes(rnd.Next(60)));
            for (var k = 0; k < rnd.Next(3, 12); k++) db.Evento("Voucher removido", null, "Hóspede demo · Partida", "robô", dia.AddHours(6).AddMinutes(k));
            for (var k = 0; k < 48 && dia.AddMinutes(30 * k) < DateTime.Now; k++) db.Evento("Sincronização", null, "demo", "robô", dia.AddMinutes(30 * k));
        }
        db.Evento("Acesso desativado", null, "demo · motivo: check-out antecipado", "admin (ti)", DateTime.Today.AddDays(-3).AddHours(11));
        db.Evento("Voucher trocado", null, "demo · código vazado", "admin (ti)", DateTime.Today.AddDays(-1).AddHours(16));
        db.Evento("Saída detectada", null, "demo · remover amanhã", "robô", DateTime.Today.AddHours(8));
        db.Evento("Sincronização falhou", null, "não consegui baixar Hóspedes na Casa (THEx devolveu erro)", "robô", DateTime.Today.AddDays(-4).AddHours(10));
        db.Evento("Erro", null, "Erro ao criar voucher de demo.hospede: UniFi não respondeu", "robô", DateTime.Today.AddDays(-4).AddHours(10).AddMinutes(1));
        db.RegistrarConexao(f.Id, "aa:bb:cc:00:11:22", "10.0.20.31", "Celular Fernanda", DateTime.Now.AddHours(-3), DateTime.Now, TimeSpan.FromMinutes(15));
        db.RegistrarConexao(1, "aa:bb:cc:33:44:55", "10.0.20.57", "iPhone", DateTime.Now.AddHours(-1), DateTime.Now, TimeSpan.FromMinutes(15));
        db.RegistrarConexao(1, "aa:bb:cc:66:77:88", "10.0.20.58", "Notebook", DateTime.Now.AddMinutes(-20), DateTime.Now, TimeSpan.FromMinutes(15));
    }
}
