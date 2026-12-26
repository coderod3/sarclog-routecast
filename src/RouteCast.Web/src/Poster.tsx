export function Poster() {
  return (
    <figure className="poster">
      <svg viewBox="0 0 900 1000" preserveAspectRatio="xMidYMid slice" role="img" aria-label="Estrada que segue do tempo aberto para uma tempestade">
        <defs>
          <linearGradient id="sky" x1="0" y1="0" x2="1" y2="1">
            <stop offset="0" stopColor="#fbe3b8" /><stop offset=".45" stopColor="#94aede" /><stop offset="1" stopColor="#263867" />
          </linearGradient>
          <linearGradient id="cloud" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stopColor="#5a70a3" /><stop offset="1" stopColor="#1c2b57" /></linearGradient>
          <linearGradient id="field" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stopColor="#7f9a5a" /><stop offset="1" stopColor="#2a4a4a" /></linearGradient>
          <linearGradient id="asphalt" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stopColor="#56617d" /><stop offset="1" stopColor="#1b2238" /></linearGradient>
          <clipPath id="rain"><path d="M470 330h470v290H430Z" /></clipPath>
        </defs>
        <path fill="url(#sky)" d="M0 0h900v1000H0Z" />
        <circle cx="150" cy="470" r="74" fill="#fff0c4" />
        <path d="M0 590c90-60 170-70 260-40s150-70 260-60 230 60 380 10v200H0Z" fill="#8097c8" />
        <path d="M0 620c130-50 210 0 330-20s260-40 570 0v120H0Z" fill="#4c659f" />
        <g clipPath="url(#rain)" stroke="#c9d3ea" strokeWidth="3" strokeLinecap="round" opacity=".55">
          {Array.from({ length: 46 }, (_, i) => (
            <path key={i} d={'M' + (480 + ((i * 97) % 440)) + ' ' + (350 + ((i * 53) % 230)) + 'l-14 44'} />
          ))}
        </g>
        <path fill="url(#cloud)" d="M900 90v290H470c-52 0-84-34-80-74 4-38 38-60 72-58 4-52 46-88 98-82 22-52 74-84 134-72 38-36 142-46 206-4Z" />
        <path d="M900 90v90c-60-44-130-40-170-4-60-20-112 6-134 52-50-10-92 18-100 60-34-4-66 12-78 34-6-46 28-76 44-74 4-52 46-88 98-82 22-52 74-84 134-72 38-36 142-46 206-4Z" fill="#8a9dcb" />
        <path fill="url(#field)" d="M0 650c200-30 620-30 900 0v350H0Z" />
        <path fill="url(#asphalt)" d="M548 640h26l190 360H60Z" />
        <path d="M546 640h4L96 1000H60ZM572 640h4l224 360h-36Z" fill="#fff" />
        <path d="m558 662-3 14h5l1-14Zm-9 34-9 24h9l5-24Zm-18 50-19 40h16l13-40Zm-34 72-37 62h29l24-62Zm-62 100-52 82h52l32-82Z" fill="#f0b429" />
        <g>
          <path d="M96 1000V500h16v500Zm330 0V500h16v500Z" fill="#aeb3b8" />
          <path d="M106 1000V500h6v500Zm330 0V500h6v500Z" fill="#6d7378" />
          <rect x="52" y="330" width="470" height="196" rx="18" fill="#1d7d4f" />
          <rect x="62" y="340" width="450" height="176" rx="11" fill="none" stroke="#fff" strokeWidth="4" />
          <text x="86" y="396" className="poster-small">Saída recomendada</text>
          <text x="82" y="482" className="poster-big">05:40</text>
          <text x="488" y="478" textAnchor="end" className="poster-small">Risco baixo</text>
        </g>
        <g>
          <path d="M716 900V716h12v184Z" fill="#8c9196" />
          <path d="m722 566 86 86-86 86-86-86Z" fill="#f0b429" /><path d="m722 580 72 72-72 72-72-72Z" fill="none" stroke="#1b2238" strokeWidth="5" />
          <path d="M700 648a14 14 0 0 1 4-27 22 22 0 0 1 42 4 13 13 0 0 1 0 23Zm4 14-6 16m22-16-6 16m22-16-6 16" fill="#1b2238" stroke="#1b2238" strokeWidth="5" strokeLinecap="round" />
        </g>
      </svg>
      <figcaption>Saiba o risco de cada trecho na hora em que o caminhão passa.</figcaption>
    </figure>
  )
}
