// Whether the page is on a phone: MovieDiscover.razor.css asks the same.
export const isPhone = () => matchMedia('(max-width: 640.98px) and (hover: none)').matches;
