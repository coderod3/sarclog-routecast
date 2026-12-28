import type { ReactNode } from 'react'
import { Logo } from './ui'

const updated = '27 de dezembro de 2026'
type Section = [title: string, body: ReactNode]

const terms: Section[] = [
  ['O que é o RouteCast', <>
    <p>O RouteCast apoia o planejamento de viagens rodoviárias de carga. Ele compara rotas e horários de partida a partir da previsão do tempo, das características da via, do veículo e da carga, e calcula um índice de risco climático.</p>
    <p>O serviço é um projeto acadêmico em fase de testes. Recursos podem mudar, ficar indisponíveis ou ser encerrados.</p>
  </>],
  ['Aceite', <>
    <p>Ao criar uma conta ou aceitar um convite, você declara que leu estes termos, tem capacidade legal para aceitá-los e, quando age em nome de uma empresa, tem autorização para representá-la.</p>
  </>],
  ['Apoio à decisão', <>
    <p>O índice de risco, as sugestões de horário, as paradas e os textos do sistema são estimativas. Eles não garantem segurança, condição da via, cumprimento de prazo ou ausência de acidentes.</p>
    <p>A decisão de iniciar, manter, adiar ou interromper uma viagem é sempre da empresa e do motorista, que devem avaliar as condições reais e seguir as orientações das autoridades, da concessionária e da sinalização.</p>
  </>],
  ['Dados de terceiros', <>
    <p>Rotas, mapas, previsão do tempo, avisos meteorológicos e tipo de pavimento vêm de provedores externos. Esses dados podem conter erros, atrasos ou lacunas. O sistema mostra a fonte e o horário da previsão e sinaliza o que está faltando.</p>
    <p>Restrições de circulação, altura, peso, produtos perigosos, pedágios e interdições devem ser confirmadas nos canais oficiais antes da partida.</p>
  </>],
  ['Jornada do motorista', <>
    <p>As paradas são calculadas a partir da legislação e das regras informadas pela empresa. O RouteCast não controla a jornada efetiva, o descanso anterior à viagem nem o tempo de espera, carga ou descarga.</p>
    <p>O cumprimento da Lei nº 13.103/2015, dos acordos coletivos e das demais normas de trabalho e de trânsito cabe à empresa e ao motorista.</p>
  </>],
  ['Responsabilidades de quem usa', <>
    <ul>
      <li>Informar dados corretos e atualizados sobre veículos, cargas, motoristas e viagens.</li>
      <li>Manter a senha em sigilo e responder pelo uso da própria conta.</li>
      <li>Convidar apenas pessoas autorizadas e retirar o acesso de quem deixar a equipe.</li>
      <li>Não usar o aplicativo enquanto dirige.</li>
      <li>Não tentar acessar dados de outras empresas, sobrecarregar o serviço, copiar o sistema ou extrair dados dos provedores.</li>
    </ul>
  </>],
  ['Conexões entre empresas', <>
    <p>O RouteCast aponta empresas com espaço livre e empresas com carga no mesmo caminho. Ele não é transportadora nem intermediário: não cobra frete, não contrata e não verifica documentos, seguro ou habilitação.</p>
    <p>Preço, contrato, seguro, documentos fiscais e responsabilidade pela carga são combinados diretamente entre as empresas, que devem conferir os dados uma da outra antes de fechar.</p>
  </>],
  ['Planos e limites', <>
    <p>Cada plano tem um limite mensal de rotas analisadas, e o plano Gratuito fecha uma conexão por mês. Os provedores também impõem limites, que podem adiar uma análise. </p>
    <p>Os planos pagos são cobrados por mês, com renovação automática, em página da Stripe. O valor aparece antes da contratação. No Escalável, cada rota além das incluídas é cobrada na fatura seguinte. Você pode mudar ou cancelar a qualquer momento em Plano e assinatura, e o plano pago continua até o fim do período já pago.</p>
    <p>Durante a fase de testes, o pagamento funciona em modo de demonstração e nenhum valor é cobrado.</p>
  </>],
  ['Limite de responsabilidade', <>
    <p>O serviço é oferecido no estado em que se encontra, sem garantia de funcionamento contínuo ou de resultado. Na extensão permitida pela lei, o RouteCast, seus autores e colaboradores não respondem por:</p>
    <ul>
      <li>acidentes, danos a pessoas, veículos ou cargas, multas, atrasos e perda de receita relacionados a decisões de viagem;</li>
      <li>erros, atrasos ou indisponibilidade dos provedores externos, da internet ou dos equipamentos do usuário;</li>
      <li>uso em desacordo com estes termos ou com base em dados incorretos informados pelo usuário.</li>
    </ul>
    <p>Nada nestes termos afasta responsabilidades que a lei não permite excluir.</p>
  </>],
  ['Suspensão e encerramento', <>
    <p>Você pode deixar de usar o serviço a qualquer momento e pedir o encerramento da conta. O acesso pode ser suspenso em caso de violação destes termos, risco à segurança ou exigência legal.</p>
  </>],
  ['Propriedade intelectual', <>
    <p>O sistema, a marca e os textos pertencem aos autores do RouteCast. Os dados cadastrados continuam sendo da empresa que os informou. Mapas e previsões seguem as licenças dos respectivos provedores.</p>
  </>],
  ['Alterações, lei e contato', <>
    <p>Estes termos podem ser atualizados. A data da versão vigente aparece no início da página, e mudanças relevantes serão avisadas no sistema ou por e-mail.</p>
    <p>Aplica-se a lei brasileira. Fica preservado o foro que a lei garantir ao usuário. Para falar conosco, responda a qualquer e-mail enviado pelo RouteCast.</p>
  </>],
]

const privacy: Section[] = [
  ['Quem trata os dados', <>
    <p>Esta política segue a Lei Geral de Proteção de Dados Pessoais (Lei nº 13.709/2018). A empresa que cadastra a equipe e as viagens decide sobre esses dados e é a controladora deles. O RouteCast os trata em nome da empresa, para prestar o serviço, e é controlador apenas dos dados necessários para criar e proteger as contas.</p>
  </>],
  ['Dados que usamos', <>
    <ul>
      <li><strong>Conta:</strong> nome, e-mail, CPF ou CNPJ, papel na empresa e senha, guardada apenas de forma cifrada por função de hash.</li>
      <li><strong>Operação:</strong> veículos, placas, cargas, motorista designado, origem, destino, paradas, horários e registros de início e conclusão.</li>
      <li><strong>Contato do motorista:</strong> telefone, quando informado pela empresa no convite ou por ele no perfil.</li>
      <li><strong>Uso do roteiro:</strong> quando o motorista abriu o roteiro, iniciou e concluiu a viagem.</li>
      <li><strong>Aparelhos:</strong> se você ativar as notificações, o endereço de entrega criado pelo navegador e o tipo de aparelho.</li>
      <li><strong>Assinatura:</strong> plano, valor, situação e período de cada cobrança. Não recebemos nem guardamos os dados do cartão.</li>
      <li><strong>Conexões:</strong> espaço oferecido, cargas a transportar, locais, prazos e telefone da empresa, quando informado.</li>
      <li><strong>Segurança:</strong> endereço IP, usado para limitar tentativas de acesso, e o histórico de ações em cada viagem.</li>
    </ul>
    <p>Não coletamos a localização do motorista durante a viagem, não pedimos dados sensíveis e não vendemos dados.</p>
  </>],
  ['Para que usamos', <>
    <ul>
      <li>Executar o contrato: criar a conta, analisar rotas, programar viagens e enviar avisos.</li>
      <li>Atender ao interesse legítimo de proteger o serviço, evitar abuso e corrigir falhas.</li>
      <li>Cumprir obrigações legais e exercer direitos em processos.</li>
    </ul>
  </>],
  ['Com quem compartilhamos', <>
    <p>Enviamos a cada provedor somente o necessário para a função dele:</p>
    <ul>
      <li><strong>HERE:</strong> endereços buscados, coordenadas, horários, dimensões e peso do veículo.</li>
      <li><strong>Visual Crossing e Open-Meteo:</strong> coordenadas do trajeto e, na previsão, o período.</li>
      <li><strong>MapTiler ou OpenStreetMap:</strong> o navegador baixa o mapa diretamente e, com isso, informa o endereço IP e a área exibida.</li>
      <li><strong>Inteligência artificial (Google ou OpenAI):</strong> apenas resultados da análise, sem nome, placa, endereço ou outro dado pessoal, e só quando o resumo é pedido.</li>
      <li><strong>Google, Apple, Mozilla ou Microsoft:</strong> conforme o navegador, entregam as notificações. O conteúdo vai cifrado, e só o seu aparelho consegue ler.</li>
      <li><strong>Stripe:</strong> e-mail do gestor, identificação da empresa e plano escolhido, para cobrar a assinatura.</li>
      <li><strong>Hospedagem, banco de dados e e-mail:</strong> armazenamento e entrega das mensagens do sistema.</li>
    </ul>
    <p>Os dados de uma empresa só ficam visíveis para outra nas conexões que ela mesma publica:</p>
    <ul>
      <li><strong>Antes do aceite:</strong> nome da empresa, cidades, trajeto aproximado, prazos, tipo e tamanho da carga e características do veículo. Produtores rurais e motoristas autônomos aparecem sem nome.</li>
      <li><strong>Depois do aceite:</strong> também os endereços de coleta e entrega e o nome, o e-mail e o telefone do responsável.</li>
    </ul>
    <p>Autoridades podem receber dados quando a lei exigir.</p>
  </>],
  ['Transferência internacional', <>
    <p>Alguns provedores mantêm servidores fora do Brasil, inclusive nos Estados Unidos. Nesses casos, a transferência serve à prestação do serviço e segue as hipóteses da LGPD.</p>
  </>],
  ['Por quanto tempo guardamos', <>
    <p>Os dados da conta e das viagens são mantidos enquanto a empresa usar o serviço. Depois do pedido de encerramento, são apagados ou anonimizados, salvo o que a lei obrigar a guardar ou o que for necessário para a defesa de direitos.</p>
  </>],
  ['Armazenamento no navegador', <>
    <p>Usamos o armazenamento do navegador para manter você conectado. Para o gestor, ele é apagado ao sair ou ao fechar a aba. Para o motorista, a sessão dura até sete dias sem uso, e os roteiros recebidos ficam salvos no aparelho para abrir sem internet. Tudo é apagado ao sair da conta.</p>
    <p>As notificações são opcionais e podem ser desativadas no perfil. Não usamos cookies de publicidade nem ferramentas de rastreamento.</p>
  </>],
  ['Segurança', <>
    <p>O acesso é separado por empresa e por papel, a sessão expira e a comunicação do serviço publicado usa HTTPS. Nenhum sistema é totalmente imune. Se houver um incidente com risco relevante, os afetados e a Autoridade Nacional de Proteção de Dados serão avisados conforme a lei.</p>
  </>],
  ['Seus direitos', <>
    <p>Você pode pedir confirmação do tratamento, acesso, correção, portabilidade, anonimização, eliminação, informação sobre compartilhamento e revisão de decisões automatizadas. Também pode reclamar à Autoridade Nacional de Proteção de Dados.</p>
    <p>Se você é motorista ou membro de uma equipe, fale primeiro com o gestor da empresa. Para falar com o RouteCast, responda a qualquer e-mail enviado pelo sistema.</p>
  </>],
  ['Alterações', <>
    <p>Esta política pode ser atualizada. A data da versão vigente aparece no início da página, e mudanças relevantes serão avisadas no sistema ou por e-mail.</p>
  </>],
]

const documents = {
  termos: { title: 'Termos de uso', sections: terms },
  privacidade: { title: 'Política de privacidade', sections: privacy },
}
export type LegalPage = keyof typeof documents

export function Legal({ page }: { page: LegalPage }) {
  const { title, sections } = documents[page]
  const other = page === 'termos' ? 'privacidade' : 'termos'
  return (
    <main className="legal">
      <a className="wordmark" href="#/"><Logo size={36} /> RouteCast</a>
      <article>
        <h1>{title}</h1>
        <p className="legal-date">Atualizado em {updated}</p>
        {sections.map(([name, body], i) => (
          <section key={name}>
            <h2>{i + 1}. {name}</h2>
            {body}
          </section>
        ))}
      </article>
      <nav aria-label="Documentos">
        <a href={'#/' + other}>{documents[other].title}</a>
        <a href="#/">Voltar ao RouteCast</a>
      </nav>
    </main>
  )
}
