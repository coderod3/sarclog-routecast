using RouteCast.Domain.Risk;

namespace RouteCast.Api.Planning;

internal static class Messages
{
    public static readonly string[] Driver = ["RouteShared", "TripRescheduled", "TripCancelled"];

    public static (string Title, string Text) Describe(string code) => code switch
    {
        "RouteShared" => ("Você tem um novo roteiro", "O gestor enviou uma viagem para você. Confira os horários, as paradas e a previsão antes de sair."),
        "TripRescheduled" => ("O horário da sua viagem mudou", "O gestor mudou o horário. Confira o novo roteiro antes de sair."),
        "TripCancelled" => ("Sua viagem foi cancelada", "O gestor cancelou esta viagem. Você não precisa fazer nada."),
        "WorseBand" => ("O risco de uma viagem subiu", "A previsão piorou desde a aprovação. Reavalie o horário ou confirme com o motorista."),
        "IndexIncrease" => ("O índice de risco de uma viagem subiu", "O índice aumentou 25 pontos ou mais desde a aprovação. Reavalie o horário."),
        "NewWarning" => ("Novo aviso do INMET no trajeto", "O INMET publicou um aviso para o caminho de uma viagem programada."),
        "Recovered" => ("O risco voltou ao nível aprovado", "A previsão melhorou e a viagem saiu do alerta."),
        "LateStart" => ("Viagem ainda não iniciada", "O horário de saída passou e o motorista não confirmou o início."),
        "Completed" => ("Viagem concluída", "O motorista confirmou a chegada ao destino."),
        "DriverHelp" => ("O motorista pediu ajuda", "Ligue para o motorista agora. A localização está na página da viagem."),
        "DriverStopped" => ("O motorista parou por segurança", "O motorista parou em local seguro por causa das condições do caminho."),
        "DriverBreakdown" => ("Problema no caminhão", "O motorista informou um problema no veículo. Combine o atendimento com ele."),
        "DriverResumed" => ("O motorista voltou a seguir viagem", "A parada terminou e a viagem continua."),
        "UsageNear" => ("Sua empresa usou 80% das rotas do mês", "Veja quanto falta e, se precisar, mude de plano antes do limite."),
        "UsageReached" => ("Sua empresa usou todas as rotas do mês", "Veja as opções do plano para continuar analisando viagens."),
        "UsageExcess" => ("Começou a cobrança por rota excedente", "As rotas incluídas no plano acabaram. Cada nova rota deste mês custa R$ 2,20."),
        "PaymentFailed" => ("O pagamento do plano não foi aprovado", "Atualize a forma de pagamento para manter o plano."),
        "PlanEnded" => ("Sua empresa voltou ao plano Gratuito", "A assinatura terminou. As viagens já programadas continuam valendo."),
        "NewOpportunities" => ("Novas oportunidades de transporte", "Há empresas compatíveis com o que a sua publicou."),
        "InterestReceived" => ("Uma empresa tem interesse", "Entre para ver os detalhes e aceitar ou recusar."),
        "ConnectionAccepted" => ("Sua conexão foi aceita", "O contato da outra empresa já está disponível."),
        "ConnectionDeclined" => ("A conexão foi recusada", "A outra empresa recusou. Sua publicação continua disponível para outras."),
        "ConnectionClosed" => ("Uma oportunidade foi encerrada", "Uma oportunidade em que você tinha interesse não está mais disponível."),
        "ConnectionChanged" => ("O horário de uma coleta mudou", "Confira se o novo horário ainda atende."),
        "ConnectionCancelled" => ("A viagem de uma conexão foi cancelada", "Sua demanda voltou a ficar disponível para outras empresas."),
        _ => ("Aviso do RouteCast", code)
    };

    public static string Risk(RiskLevel? level) => level == RiskLevel.Critical ? "Risco crítico" : "Risco alto";
}
